using System.Text.Json;
using System.Text.Json.Serialization;
using LiBot.Application.Models;
using LiBot.Application.Interfaces;
using LiBot.Application.Workflow.BookGuidance;
using LiBot.Domain.Enums;
using LiBot.Infrastructure.Workflow;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

/// <summary>Dữ liệu hỗ trợ workflow, gồm kiểm kê sách và báo cáo tuần tra.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
[Route("api/workflow-data")]
public sealed class WorkflowDataController(
    IWorkflowDataService dataService,
    IPatrolNotificationPublisher patrolNotifications,
    IInventoryWorkflowRepository inventoryRepository,
    IPatrolEvidenceStorage patrolEvidenceStorage,
    IConfiguration configuration,
    ILogger<WorkflowDataController> logger) : ControllerBase
{
    private static readonly SemaphoreSlim PatrolEvidenceLock = new(1, 1);
    private static readonly SemaphoreSlim InventoryEvidenceLock = new(1, 1);
    private static readonly SemaphoreSlim InventoryVisualCheckLock = new(1, 1);

    /// <summary>Ghi nhận một barcode đã quét trong nhiệm vụ kiểm kê.</summary>
    [HttpPost("inventory/scan")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<IActionResult> RecordInventoryScan(InventoryScanRequest request, CancellationToken cancellationToken)
    {
        if (request.JobId == Guid.Empty || string.IsNullOrWhiteSpace(request.Code))
            return BadRequest(new { message = "jobId and qrCode are required." });
        var task = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (task is null)
            return NotFound(new { message = "Job task not found." });

        var barcode = request.Code!.Trim();
        if (string.IsNullOrWhiteSpace(request.ShelfCode))
            return BadRequest(new { message = "shelfCode is required for a physical inventory scan." });
        if (request.LevelNumber is not null and not (1 or 2))
            return BadRequest(new { message = "levelNumber must be 1 or 2." });
        var shelfLevelId = await dataService.ResolveShelfLevelAsync(request.ShelfCode, request.LevelNumber, cancellationToken);
        if (shelfLevelId is null)
            return BadRequest(new { message = $"No active shelf level was found for shelf '{request.ShelfCode}'." });
        var item = await dataService.GetInventoryBookAsync(barcode, cancellationToken);
        var known = item is not null;
        var expectedShelfLevelId = item?.ExpectedShelfLevelId;
        var expectedShelfCode = expectedShelfLevelId is not null ? item?.ExpectedShelfCode : null;
        var misplaced = known && shelfLevelId is Guid scannedShelf && expectedShelfLevelId is Guid expected && scannedShelf != expected;

        if (item is not null)
        {
            await dataService.RecordInventoryAsync(barcode, shelfLevelId, cancellationToken);
        }

        var scan = new
        {
            barcode,
            qrCode = barcode,
            shelfCode = request.ShelfCode,
            shelfLevelId,
            levelNumber = request.LevelNumber,
            known,
            misplaced,
            expectedShelfCode,
            scannedAt = DateTime.UtcNow
        };
        await dataService.AppendJobStepDataAsync(request.JobId, "INVENTORY_SCAN", JsonSerializer.Serialize(scan), cancellationToken);
        return Ok(scan);
    }

    /// <summary>Lấy các barcode đã quét trong nhiệm vụ kiểm kê đang chạy hoặc đã hoàn tất.</summary>
    [HttpGet("inventory/scans/{jobId:guid}")]
    public async Task<IActionResult> GetInventoryScans(
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var task = await dataService.GetJobAsync(jobId, cancellationToken);
        if (task is null)
            return NotFound(new { message = "Job task not found." });

        var scanData = await dataService.GetJobEventDataAsync(jobId, "INVENTORY_SCAN", cancellationToken);
        var scans = new List<JsonElement>();
        foreach (var value in scanData)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            try
            {
                using var document = JsonDocument.Parse(value);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;

                if (TryGetProperty(root, "barcode", out _))
                {
                    scans.Add(root.Clone());
                    continue;
                }

                if (!TryGetProperty(root, "scanned_items", out var items)
                    || items.ValueKind != JsonValueKind.Array)
                    continue;

                var shelfCode = TryGetProperty(root, "shelf_code", out var shelfCodeValue)
                    && shelfCodeValue.ValueKind == JsonValueKind.String
                    ? shelfCodeValue.GetString()
                    : null;
                var scannedAt = TryGetProperty(root, "scanned_at", out var scannedAtValue)
                    && scannedAtValue.ValueKind == JsonValueKind.String
                    ? scannedAtValue.GetString()
                    : DateTime.UtcNow.ToString("O");
                var verificationByBarcode = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                if (TryGetProperty(root, "verified_book_items", out var verifiedItems)
                    && verifiedItems.ValueKind == JsonValueKind.Array)
                {
                    foreach (var verifiedItem in verifiedItems.EnumerateArray())
                    {
                        if (TryGetProperty(verifiedItem, "qr_code", out var verifiedBarcode)
                            && verifiedBarcode.ValueKind == JsonValueKind.String
                            && !string.IsNullOrWhiteSpace(verifiedBarcode.GetString()))
                            verificationByBarcode[verifiedBarcode.GetString()!] = verifiedItem;
                    }
                }

                foreach (var item in items.EnumerateArray())
                {
                    if (!TryGetProperty(item, "qr_code", out var barcodeValue)
                        || barcodeValue.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(barcodeValue.GetString()))
                        continue;

                    var barcode = barcodeValue.GetString()!;
                    verificationByBarcode.TryGetValue(barcode, out var verification);
                    var hasVerification = verification.ValueKind == JsonValueKind.Object;
                    var status = hasVerification && TryGetProperty(verification, "status", out var statusValue)
                        && statusValue.ValueKind == JsonValueKind.String
                        ? statusValue.GetString()
                        : "SCANNED";
                    var known = hasVerification && TryGetProperty(verification, "known", out var knownValue)
                        && knownValue.ValueKind == JsonValueKind.True;
                    var misplaced = hasVerification && TryGetProperty(verification, "misplaced", out var misplacedValue)
                        && misplacedValue.ValueKind == JsonValueKind.True;
                    var levelNumber = TryGetProperty(item, "level_number", out var levelValue)
                        && levelValue.TryGetInt32(out var level)
                        ? level
                        : (int?)null;
                    var shelfLevelId = hasVerification && TryGetProperty(verification, "actual_shelf_level_id", out var actualLevelValue)
                        && actualLevelValue.ValueKind == JsonValueKind.String
                        ? actualLevelValue.GetString()
                        : null;

                    scans.Add(JsonSerializer.SerializeToElement(new
                    {
                        barcode,
                        qrCode = barcode,
                        shelfCode,
                        shelfLevelId,
                        levelNumber,
                        known,
                        misplaced,
                        expectedShelfCode = (string?)null,
                        scannedAt,
                        status
                    }));
                }
            }
            catch (JsonException)
            {
                // Ignore malformed historical scan events.
            }
        }

        return Ok(scans);
    }

    private static bool TryGetProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    /// <summary>Creates a misplaced-book issue for a previously recorded inventory scan.</summary>
    [HttpPost("inventory/issues")]
    public async Task<IActionResult> AddInventoryIssue(InventoryIssueRequest request, CancellationToken cancellationToken)
    {
        if (request.JobId == Guid.Empty || string.IsNullOrWhiteSpace(request.Barcode)
            || request.ScannedAt == default)
            return BadRequest(new { message = "jobId, barcode and scannedAt are required." });
        if (!string.Equals(request.IssueType?.Trim(), "MISPLACED", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Only issueType MISPLACED is supported." });

        var task = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (task is null)
            return NotFound(new { message = "Job task not found." });

        var scanEvents = await dataService.GetJobEventDataAsync(request.JobId, "INVENTORY_SCAN", cancellationToken);
        JsonElement matchingScan = default;
        foreach (var scanData in scanEvents)
        {
            if (string.IsNullOrWhiteSpace(scanData)) continue;
            try
            {
                using var document = JsonDocument.Parse(scanData);
                var root = document.RootElement;
                if (root.TryGetProperty("barcode", out var barcode)
                    && string.Equals(barcode.GetString(), request.Barcode.Trim(), StringComparison.OrdinalIgnoreCase)
                    && root.TryGetProperty("scannedAt", out var scannedAt)
                    && DateTimeOffset.TryParse(scannedAt.GetString(), out var recordedAt)
                    && recordedAt.ToUniversalTime() == request.ScannedAt.ToUniversalTime())
                    matchingScan = root.Clone();
            }
            catch (JsonException)
            {
                // Ignore malformed historical scan events.
            }
        }

        if (matchingScan.ValueKind != JsonValueKind.Object
            || !matchingScan.TryGetProperty("misplaced", out var misplaced)
            || misplaced.ValueKind != JsonValueKind.True)
            return Conflict(new { message = "The referenced inventory scan is not marked as misplaced." });

        var existingIssues = await dataService.GetJobEventDataAsync(request.JobId, "INVENTORY_ISSUE", cancellationToken);
        foreach (var issueData in existingIssues)
        {
            if (string.IsNullOrWhiteSpace(issueData)) continue;
            try
            {
                using var document = JsonDocument.Parse(issueData);
                var issue = document.RootElement;
                if (issue.TryGetProperty("barcode", out var barcode)
                    && string.Equals(barcode.GetString(), request.Barcode.Trim(), StringComparison.OrdinalIgnoreCase)
                    && issue.TryGetProperty("scannedAt", out var scannedAt)
                    && DateTimeOffset.TryParse(scannedAt.GetString(), out var recordedAt)
                    && recordedAt.ToUniversalTime() == request.ScannedAt.ToUniversalTime())
                    return Ok(issue.Clone());
            }
            catch (JsonException)
            {
                // Ignore malformed historical issue events.
            }
        }

        var issueRecord = new
        {
            issueId = Guid.NewGuid(),
            issueType = "MISPLACED",
            jobId = request.JobId,
            barcode = request.Barcode.Trim(),
            actualShelfCode = matchingScan.TryGetProperty("shelfCode", out var shelfCode) ? shelfCode.GetString() : null,
            expectedShelfCode = matchingScan.TryGetProperty("expectedShelfCode", out var expectedShelfCode) ? expectedShelfCode.GetString() : null,
            scannedAt = request.ScannedAt.ToUniversalTime(),
            createdAtUtc = DateTime.UtcNow
        };
        await dataService.AppendJobStepDataAsync(request.JobId, "INVENTORY_ISSUE", JsonSerializer.Serialize(issueRecord), cancellationToken);

        return StatusCode(StatusCodes.Status201Created, issueRecord);
    }

    /// <summary>Tổng hợp các lượt quét và lưu/trả báo cáo kiểm kê.</summary>
    [HttpPost("inventory/reports")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<IActionResult> FinalizeInventory(InventoryFinalizeRequest request, CancellationToken cancellationToken)
    {
        var task = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (task is null)
            return NotFound(new { message = "Job task not found." });

        var events = await dataService.GetJobEventDataAsync(request.JobId, "INVENTORY_SCAN", cancellationToken);
        var scannedBarcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scannedShelfLevels = new HashSet<Guid>();
        var misplacedCount = 0;
        foreach (var data in events)
        {
            if (string.IsNullOrWhiteSpace(data)) continue;
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            if (root.TryGetProperty("barcode", out var barcode) && barcode.ValueKind == JsonValueKind.String)
                scannedBarcodes.Add(barcode.GetString()!);
            if (root.TryGetProperty("shelfLevelId", out var shelfLevel) && shelfLevel.ValueKind == JsonValueKind.String
                && Guid.TryParse(shelfLevel.GetString(), out var levelId)) scannedShelfLevels.Add(levelId);
            if (root.TryGetProperty("misplaced", out var misplaced) && misplaced.ValueKind == JsonValueKind.True)
                misplacedCount++;
        }

        var missingCount = 0;
        if (scannedShelfLevels.Count > 0)
        {
            var shelfLevelIds = scannedShelfLevels.ToArray();
            var barcodeArray = scannedBarcodes.ToArray();
            missingCount = await dataService.CountMissingBooksAsync(shelfLevelIds, barcodeArray, cancellationToken);
        }

        var reportType = string.IsNullOrWhiteSpace(request.ReportType) ? "INVENTORY" : request.ReportType.Trim().ToUpperInvariant();
        var storedReportType = reportType;
        var eventData = JsonSerializer.Serialize(new
        {
            totalBooksScanned = scannedBarcodes.Count,
            totalMisplaced = misplacedCount,
            totalMissing = missingCount
        });
        var reportId = await dataService.SaveInventoryReportAsync(request.JobId,
            request.ScopeType ?? "SHELF", scannedBarcodes.Count, Math.Max(0, scannedBarcodes.Count - misplacedCount),
            misplacedCount, missingCount, eventData, cancellationToken);
        return Ok(new { reportId, reportType = storedReportType,
            totalBooksScanned = scannedBarcodes.Count, totalMisplaced = misplacedCount, totalMissing = missingCount });
    }

    /// <summary>Lưu trạng thái kiểm tra hình ảnh cho một kệ trong nhiệm vụ kiểm kê.</summary>
    [HttpPost("inventory/visual-checks")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<IActionResult> RecordInventoryVisualCheck(
        InventoryVisualCheckRequest request,
        CancellationToken cancellationToken)
    {
        var status = request.Status?.Trim().ToUpperInvariant();
        if (request.JobId == Guid.Empty || request.ShelfId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.ShelfCode)
            || status is not ("COMPLETED" or "PARTIAL" or "UNAVAILABLE"))
            return BadRequest(new { message = "Invalid inventory visual-check status." });

        var job = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (job is null) return NotFound(new { message = "Job task not found." });
        if (await inventoryRepository.GetShelfScopeAsync(request.ShelfId, cancellationToken) is null)
            return NotFound(new { message = "Inventory shelf was not found or is inactive." });

        await InventoryVisualCheckLock.WaitAsync(cancellationToken);
        try
        {
            var existing = await dataService.GetJobEventDataAsync(request.JobId, "INVENTORY_VISUAL_CHECK", cancellationToken);
            foreach (var item in existing.Where(item => !string.IsNullOrWhiteSpace(item)))
            {
                try
                {
                    using var document = JsonDocument.Parse(item!);
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object
                        || !TryGetProperty(root, "shelf_id", out var shelf)
                        || !TryGetProperty(root, "status", out var storedStatus)
                        || !Guid.TryParse(shelf.GetString(), out var shelfId) || shelfId != request.ShelfId)
                        continue;
                    if (string.Equals(storedStatus.GetString(), status, StringComparison.OrdinalIgnoreCase))
                        return Ok(new { shelfId = request.ShelfId, status });
                }
                catch (JsonException) { /* Ignore malformed historical event data. */ }
            }

            var data = JsonSerializer.Serialize(new
            {
                job_id = request.JobId,
                shelf_id = request.ShelfId,
                shelf_code = request.ShelfCode.Trim(),
                status,
                message = string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim(),
                checked_at_utc = DateTime.UtcNow
            });
            await dataService.AppendJobStepDataAsync(request.JobId, "INVENTORY_VISUAL_CHECK", data, cancellationToken);
            return Ok(new { shelfId = request.ShelfId, status });
        }
        finally { InventoryVisualCheckLock.Release(); }
    }

    /// <summary>Lưu ảnh và kết quả phát hiện sách nghiêng trong nhiệm vụ kiểm kê.</summary>
    [HttpPost("inventory/evidence")]
    [RequestSizeLimit(8 * 1024 * 1024)]
    public async Task<IActionResult> RecordInventoryEvidence(
        InventoryEvidenceRequest request,
        CancellationToken cancellationToken)
    {
        if (request.JobId == Guid.Empty || request.ShelfId == Guid.Empty || request.ObservationId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.ShelfCode)
            || !double.IsFinite(request.Confidence) || request.Confidence < 0 || request.Confidence > 1
            || !double.IsFinite(request.TiltDegrees) || request.TiltDegrees < 15 || request.TiltDegrees > 90
            || request.ObservedAtUtc == default
            || string.IsNullOrWhiteSpace(request.ImageBase64) || request.ImageBase64.Length > 6_000_000)
            return BadRequest(new { message = "Invalid inventory visual evidence." });
        byte[] image;
        try
        {
            image = Convert.FromBase64String(request.ImageBase64);
            if (image.Length < 3 || image[0] != 0xff || image[1] != 0xd8 || image[2] != 0xff)
                return BadRequest(new { message = "Evidence must be a JPEG image." });
        }
        catch (FormatException) { return BadRequest(new { message = "Invalid evidence image." }); }

        var job = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (job is null) return NotFound(new { message = "Job task not found." });
        if (await inventoryRepository.GetShelfScopeAsync(request.ShelfId, cancellationToken) is null)
            return NotFound(new { message = "Inventory shelf was not found or is inactive." });

        await InventoryEvidenceLock.WaitAsync(cancellationToken);
        try
        {
            var existing = await dataService.GetJobEventDataAsync(request.JobId, "INVENTORY_TILT_OBSERVATION", cancellationToken);
            foreach (var item in existing.Where(item => !string.IsNullOrWhiteSpace(item)))
            {
                try
                {
                    using var document = JsonDocument.Parse(item!);
                    var root = document.RootElement;
                    if (root.ValueKind == JsonValueKind.Object
                        && TryGetProperty(root, "observation_id", out var id)
                        && id.ValueKind == JsonValueKind.String
                        && Guid.TryParse(id.GetString(), out var storedId) && storedId == request.ObservationId)
                        return Ok(new { observationId = request.ObservationId });
                }
                catch (JsonException) { /* Ignore malformed historical event data. */ }
            }

            if (!patrolEvidenceStorage.IsConfigured)
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Evidence image storage is not configured." });
            var objectKey = EvidenceObjectKey.ForDate(request.JobId, request.ObservationId, request.ObservedAtUtc);
            try
            {
                await patrolEvidenceStorage.UploadAsync(objectKey, "image/jpeg", image, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Inventory evidence upload failed for {ObservationId}.", request.ObservationId);
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Inventory evidence upload failed." });
            }

            var data = JsonSerializer.Serialize(new
            {
                observation_id = request.ObservationId,
                job_id = request.JobId,
                shelf_id = request.ShelfId,
                shelf_code = request.ShelfCode.Trim(),
                category = "LEANING_BOOK_PRESENT",
                confidence = request.Confidence,
                tilt_degrees = request.TiltDegrees,
                observed_at_utc = request.ObservedAtUtc,
                object_key = objectKey
            });
            await dataService.AppendJobStepDataAsync(request.JobId, "INVENTORY_TILT_OBSERVATION", data, cancellationToken);
            return Ok(new { observationId = request.ObservationId });
        }
        finally { InventoryEvidenceLock.Release(); }
    }

    /// <summary>Returns a short-lived image URL or a legacy inline image for an inventory observation.</summary>
    [HttpGet("inventory/evidence/{observationId:guid}/download-url")]
    public async Task<IActionResult> GetInventoryEvidenceDownloadUrl(
        Guid observationId, [FromQuery] Guid jobId, CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty || observationId == Guid.Empty)
            return BadRequest(new { message = "jobId and observationId are required." });
        if (await dataService.GetJobAsync(jobId, cancellationToken) is null)
            return NotFound(new { message = "Job task not found." });

        var events = await dataService.GetJobEventDataAsync(jobId, "INVENTORY_TILT_OBSERVATION", cancellationToken);
        var match = events.FirstOrDefault(item => HasEvidenceId(item, observationId));
        if (match is null) return NotFound(new { message = "Inventory evidence was not found." });
        var objectKey = ReadObjectKey(match);
        if (objectKey is not null)
        {
            if (!IsValidEvidenceObjectKey(match, objectKey, jobId, observationId, allowLegacyPatrol: false))
                return NotFound(new { message = "Inventory evidence was not found." });
            if (!patrolEvidenceStorage.IsConfigured)
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Evidence image storage is not configured." });
            var lifetime = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("PatrolEvidenceStorage:PresignedUrlMinutes", 5), 1, 15));
            return Ok(new { observationId, downloadUrl = patrolEvidenceStorage.CreateDownloadUrl(objectKey, lifetime), expiresAtUtc = DateTimeOffset.UtcNow.Add(lifetime) });
        }
        try
        {
            using var document = JsonDocument.Parse(match);
            if (document.RootElement.TryGetProperty("image_base64", out var image) && image.ValueKind == JsonValueKind.String)
            {
                var encoded = image.GetString();
                if (!string.IsNullOrWhiteSpace(encoded) && IsJpeg(Convert.FromBase64String(encoded)))
                    return Ok(new { observationId, imageBase64 = encoded, contentType = "image/jpeg" });
            }
        }
        catch (Exception exception) when (exception is JsonException or FormatException) { }
        return NotFound(new { message = "Inventory evidence image was not found." });
    }

    /// <summary>Creates a short-lived R2 upload URL for one patrol image.</summary>
    [HttpPost("patrol/evidence/upload-url")]
    public async Task<IActionResult> CreatePatrolEvidenceUploadUrl(
        PatrolEvidenceUploadUrlRequest request, CancellationToken cancellationToken)
    {
        if (!patrolEvidenceStorage.IsConfigured)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Patrol image storage is not configured." });
        if (request.JobId == Guid.Empty || request.EvidenceId == Guid.Empty
            || !string.Equals(request.ContentType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Invalid patrol image upload request." });

        var job = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (job is null) return NotFound(new { message = "Job task not found." });

        var lifetimeMinutes = Math.Clamp(configuration.GetValue("PatrolEvidenceStorage:PresignedUrlMinutes", 5), 1, 15);
        var objectKey = request.ObservedAtUtc is { } observed && observed != default
            ? EvidenceObjectKey.ForDate(request.JobId, request.EvidenceId, observed)
            : EvidenceObjectKey.LegacyPatrol(request.JobId, request.EvidenceId);
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(lifetimeMinutes);
        return Ok(new
        {
            evidenceId = request.EvidenceId,
            objectKey,
            uploadUrl = patrolEvidenceStorage.CreateUploadUrl(objectKey, "image/jpeg", TimeSpan.FromMinutes(lifetimeMinutes)),
            contentType = "image/jpeg",
            expiresAtUtc = expiresAt
        });
    }

    /// <summary>Stores patrol evidence metadata after its JPEG has reached R2.</summary>
    [HttpPost("patrol/evidence")]
    [RequestSizeLimit(12 * 1024 * 1024)]
    public async Task<IActionResult> RecordPatrolEvidence(PatrolEvidenceRequest request, CancellationToken cancellationToken)
    {
        var evidenceId = request.EvidenceId != Guid.Empty ? request.EvidenceId : request.ObservationId;
        var requestedCategory = request.Category;
        var evidenceType = NormalizeEvidenceType(request.EvidenceType);
        var category = string.IsNullOrWhiteSpace(requestedCategory) ? null : ReadObservationCategory(
            JsonSerializer.SerializeToElement(new { category = requestedCategory }));
        var severity = NormalizePatrolSeverity(request.Severity, category);
        var message = string.IsNullOrWhiteSpace(request.Message)
            ? category is null ? null : PatrolObservationMessage(category)
            : request.Message.Trim();
        if (request.JobId == Guid.Empty || evidenceId == Guid.Empty
            || evidenceType is null
            || request.ObservedAtUtc == default
            || (evidenceType == "OBSERVATION" && (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(request.PathId)))
            || (request.ImageBase64?.Length ?? 0) > 8_500_000)
            return BadRequest(new { message = "Invalid patrol evidence." });
        var job = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (job is null) return NotFound(new { message = "Job task not found." });

        await PatrolEvidenceLock.WaitAsync(cancellationToken);
        try
        {
            var eventType = evidenceType == "ENDPOINT_CAPTURE" ? "PATROL_ENDPOINT_CAPTURE" : "PATROL_OBSERVATION";
            var existing = await dataService.GetJobEventDataAsync(request.JobId, eventType, cancellationToken);
            var existingForEvidence = existing.Where(item => HasEvidenceId(item, evidenceId)).ToArray();
            var existingKey = existingForEvidence.Select(ReadObjectKey).FirstOrDefault(key => key is not null);
            if (existingKey is not null)
                return Ok(new { evidenceId, objectKey = existingKey, uploadStatus = "UPLOADED" });

            var legacyKey = EvidenceObjectKey.LegacyPatrol(request.JobId, evidenceId);
            var objectKey = string.IsNullOrWhiteSpace(request.ImageBase64) && request.ObjectKey == legacyKey
                ? legacyKey
                : request.Sequence.HasValue || request.EndpointId.HasValue
                    ? ObjectStorageKey.PatrolEndpointImage(request.JobId, request.Sequence ?? 1, request.EndpointName, evidenceId, request.ObservedAtUtc)
                    : EvidenceObjectKey.ForDate(request.JobId, evidenceId, request.ObservedAtUtc);
            var uploadStatus = string.IsNullOrWhiteSpace(request.UploadStatus)
                ? "UPLOADED"
                : request.UploadStatus.Trim().ToUpperInvariant();
            if (uploadStatus is not ("UPLOADED" or "FAILED"))
                return BadRequest(new { message = "uploadStatus must be UPLOADED or FAILED." });
            if (existingForEvidence.Length > 0 && uploadStatus == "FAILED")
                return Ok(new { evidenceId, objectKey = (string?)null, uploadStatus, message });
            long? imageSize = null;
            byte[]? imageBytes = null;
            if (uploadStatus == "UPLOADED" && !string.IsNullOrWhiteSpace(request.ImageBase64))
            {
                try { imageBytes = Convert.FromBase64String(request.ImageBase64); }
                catch (FormatException) { return BadRequest(new { message = "Invalid evidence image." }); }
                if (!IsJpeg(imageBytes) || imageBytes.Length > 6 * 1024 * 1024)
                    return BadRequest(new { message = "Evidence must be a JPEG image no larger than 6 MB." });
                imageSize = imageBytes.Length;
            }
            if (uploadStatus == "UPLOADED" && !patrolEvidenceStorage.IsConfigured)
            {
                uploadStatus = "FAILED";
                message = "Patrol image storage is not configured.";
            }
            if (uploadStatus == "UPLOADED")
            {
                if (imageBytes is not null)
                {
                    try
                    {
                        await patrolEvidenceStorage.UploadAsync(objectKey, "image/jpeg", imageBytes, cancellationToken);
                    }
                    catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        logger.LogError(exception, "Patrol image upload failed for evidence {EvidenceId}.", evidenceId);
                        uploadStatus = "FAILED";
                        message = $"Patrol image upload failed ({exception.GetType().Name}).";
                    }
                }
                else
                {
                    if (!string.Equals(request.ObjectKey, objectKey, StringComparison.Ordinal))
                        return BadRequest(new { message = "objectKey does not match the upload ticket." });
                    imageSize = await patrolEvidenceStorage.GetObjectSizeAsync(objectKey, cancellationToken);
                    if (imageSize is null)
                        return Conflict(new { message = "The patrol image has not been uploaded to R2." });
                    if (imageSize is <= 0 or > 6 * 1024 * 1024)
                        return BadRequest(new { message = "Patrol images must be no larger than 6 MB." });
                }
            }

            var observedAt = request.ObservedAtUtc.ToUniversalTime();
            var data = JsonSerializer.Serialize(new
            {
                evidence_id = evidenceId,
                job_id = request.JobId,
                path_id = request.PathId,
                endpoint_id = request.EndpointId,
                endpoint_name = request.EndpointName,
                category,
                object_label = request.ObjectLabel,
                confidence = request.Confidence,
                sensor_sources = request.SensorSources,
                robot_pose = request.RobotPose,
                classification_error = request.ClassificationError,
                observed_at = observedAt,
                upload_status = uploadStatus,
                failure_message = uploadStatus == "FAILED" ? message : null,
                object_key = uploadStatus == "UPLOADED" ? objectKey : null,
                image_url = uploadStatus == "UPLOADED" && Request is { } httpRequest
                    ? $"{httpRequest.Scheme}://{httpRequest.Host}/api/workflow-data/patrol/evidence/{evidenceId}/image?jobId={request.JobId}"
                    : null,
                content_type = uploadStatus == "UPLOADED" ? "image/jpeg" : null,
                size_bytes = imageSize
            });
            await dataService.AppendJobStepDataAsync(request.JobId, eventType, data, cancellationToken);
            if (uploadStatus == "UPLOADED" && (request.EndpointId.HasValue || request.Sequence.HasValue))
            {
                await dataService.RecordPatrolItemCapturedAsync(
                    request.JobId,
                    request.Sequence,
                    request.EndpointId,
                    request.EndpointName,
                    objectKey,
                    observedAt.UtcDateTime,
                    cancellationToken);
            }
            await UpdatePatrolReportImagesAsync(request.JobId, cancellationToken);

            if (request.NotifyLibrarian && category is not null)
                await patrolNotifications.PublishPatrolObservationAsync(new PatrolObservationNotification(
                    request.JobId, evidenceId, category,
                    severity!, message!,
                    request.PathId, request.EndpointId, request.EndpointName,
                    observedAt.UtcDateTime), cancellationToken);

            return Ok(new
            {
                evidenceId,
                objectKey = uploadStatus == "UPLOADED" ? objectKey : null,
                uploadStatus,
                message = uploadStatus == "FAILED" ? message : null
            });
        }
        finally { PatrolEvidenceLock.Release(); }
    }

    /// <summary>Trả về báo cáo tuần tra chi tiết theo từng điểm và ảnh R2 tương ứng.</summary>
    [HttpGet("patrol/reports/{jobId:guid}")]
    public async Task<IActionResult> GetPatrolReportByJobId(Guid jobId, CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
            return BadRequest(new { message = "A valid jobId is required." });

        var report = await dataService.GetPatrolReportDetailAsync(jobId, cancellationToken);
        if (report is null)
            return NotFound(new { message = "Patrol report not found." });

        var items = report.Items.Select(item =>
        {
            var imageUrl = !string.IsNullOrWhiteSpace(item.ObjectKey) && patrolEvidenceStorage.IsConfigured
                ? patrolEvidenceStorage.CreateDownloadUrl(item.ObjectKey, TimeSpan.FromMinutes(15))
                : null;
            return item with { ImageUrl = imageUrl };
        }).ToList();

        return Ok(report with { Items = items });
    }

    /// <summary>Returns a short-lived download URL for evidence attached to the requested job.</summary>
    [HttpGet("patrol/evidence/{evidenceId:guid}/download-url")]
    public async Task<IActionResult> GetPatrolEvidenceDownloadUrl(
        Guid evidenceId, [FromQuery] Guid jobId, CancellationToken cancellationToken)
    {
        if (evidenceId == Guid.Empty || jobId == Guid.Empty)
            return BadRequest(new { message = "jobId and evidenceId are required." });
        if (!patrolEvidenceStorage.IsConfigured)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Patrol image storage is not configured." });
        var job = await dataService.GetJobAsync(jobId, cancellationToken);
        if (job is null) return NotFound(new { message = "Job task not found." });

        foreach (var eventType in new[] { "PATROL_OBSERVATION", "PATROL_ENDPOINT_CAPTURE" })
        {
            var data = await dataService.GetJobEventDataAsync(jobId, eventType, cancellationToken);
            var matching = data.FirstOrDefault(item => HasEvidenceId(item, evidenceId) && ReadObjectKey(item) is not null);
            var objectKey = ReadObjectKey(matching);
            if (objectKey is null) continue;
            if (!IsValidEvidenceObjectKey(matching, objectKey, jobId, evidenceId, allowLegacyPatrol: true))
                return NotFound(new { message = "Patrol evidence was not found." });
            var lifetime = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("PatrolEvidenceStorage:PresignedUrlMinutes", 5), 1, 15));
            return Ok(new { evidenceId, downloadUrl = patrolEvidenceStorage.CreateDownloadUrl(objectKey, lifetime), expiresAtUtc = DateTimeOffset.UtcNow.Add(lifetime) });
        }
        return NotFound(new { message = "Patrol evidence image was not found." });
    }

    /// <summary>Redirects to a short-lived storage URL for an image retained in a patrol report.</summary>
    [HttpGet("patrol/evidence/{evidenceId:guid}/image")]
    public async Task<IActionResult> ViewPatrolEvidence(Guid evidenceId, [FromQuery] Guid jobId,
        CancellationToken cancellationToken)
    {
        if (evidenceId == Guid.Empty || jobId == Guid.Empty)
            return BadRequest(new { message = "jobId and evidenceId are required." });
        if (!patrolEvidenceStorage.IsConfigured)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Patrol image storage is not configured." });

        foreach (var eventType in new[] { "PATROL_OBSERVATION", "PATROL_ENDPOINT_CAPTURE" })
        {
            var data = await dataService.GetJobEventDataAsync(jobId, eventType, cancellationToken);
            var matching = data.FirstOrDefault(item => HasEvidenceId(item, evidenceId) && ReadObjectKey(item) is not null);
            var objectKey = ReadObjectKey(matching);
            if (objectKey is null) continue;
            if (!IsValidEvidenceObjectKey(matching, objectKey, jobId, evidenceId, allowLegacyPatrol: true))
                return NotFound(new { message = "Patrol evidence was not found." });
            var lifetime = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("PatrolEvidenceStorage:PresignedUrlMinutes", 5), 1, 15));
            return Redirect(patrolEvidenceStorage.CreateDownloadUrl(objectKey, lifetime));
        }
        return NotFound(new { message = "Patrol evidence image was not found." });
    }

    [HttpPost("patrol/observations")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<IActionResult> RecordPatrolObservation(PatrolObservationRequest request, CancellationToken cancellationToken)
    {
        var task = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (task is null)
            return NotFound(new { message = "Job task not found." });
        if (request.Observation.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return BadRequest(new { message = "observation is required." });
        var category = ReadObservationCategory(request.Observation);
        var data = JsonSerializer.Serialize(new { category, observation = request.Observation, observedAt = DateTime.UtcNow });
        await dataService.AppendJobStepDataAsync(request.JobId, "PATROL_OBSERVATION", data, cancellationToken);
        return Ok(new { category });
    }

    /// <summary>Tổng hợp quan sát và lưu/trả báo cáo tuần tra.</summary>
    [HttpPost("patrol/reports")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<IActionResult> FinalizePatrol(PatrolFinalizeRequest request, CancellationToken cancellationToken)
    {
        var task = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (task is null)
            return NotFound(new { message = "Job task not found." });
        var images = await GetPatrolImagesAsync(request.JobId, cancellationToken);
        var reportData = JsonSerializer.Serialize(new { status = "COMPLETED", job_id = request.JobId, images });
        var completedAt = DateTime.UtcNow;
        var reportId = await dataService.SavePatrolReportAsync(request.JobId, new PatrolReportWriteData(
            PatrolReportStatus.Complete, reportData), cancellationToken);
        await patrolNotifications.PublishPatrolCompletedAsync(new PatrolCompletedNotification(
            request.JobId, reportId, "PATROL", images.Length, 0, 0, 0,
            completedAt), cancellationToken);
        return Ok(new { reportId, status = "COMPLETED", images });
    }

    private static object? ParsePatrolEvidenceImage(string data)
    {
        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            if (!TryGetProperty(root, "evidence_id", out var evidenceId)
                || evidenceId.ValueKind != JsonValueKind.String
                || !TryGetProperty(root, "object_key", out var objectKey)
                || objectKey.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(objectKey.GetString()))
                return null;
            TryGetProperty(root, "category", out var category);
            TryGetProperty(root, "observed_at", out var observedAt);
            TryGetProperty(root, "endpoint_id", out var endpointId);
            TryGetProperty(root, "endpoint_name", out var endpointName);
            TryGetProperty(root, "image_url", out var imageUrl);
            return new
            {
                evidence_id = evidenceId.GetString(),
                object_key = objectKey.GetString(),
                endpoint_id = endpointId.ValueKind == JsonValueKind.String ? endpointId.GetString() : null,
                endpoint_name = endpointName.ValueKind == JsonValueKind.String ? endpointName.GetString() : null,
                image_url = imageUrl.ValueKind == JsonValueKind.String ? imageUrl.GetString() : null,
                category = category.ValueKind == JsonValueKind.String ? category.GetString() : null,
                observed_at = observedAt.ValueKind == JsonValueKind.String ? observedAt.GetString() : null
            };
        }
        catch (JsonException) { return null; }
    }

    private async Task<object[]> GetPatrolImagesAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var evidenceData = (await dataService.GetJobEventDataAsync(jobId, "PATROL_OBSERVATION", cancellationToken))
            .Concat(await dataService.GetJobEventDataAsync(jobId, "PATROL_ENDPOINT_CAPTURE", cancellationToken));
        return evidenceData
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => ParsePatrolEvidenceImage(item!))
            .Where(item => item is not null)
            .Cast<object>()
            .ToArray();
    }

    private async Task UpdatePatrolReportImagesAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var images = await GetPatrolImagesAsync(jobId, cancellationToken);
        await dataService.SavePatrolReportAsync(jobId, new PatrolReportWriteData(
            PatrolReportStatus.Process,
            JsonSerializer.Serialize(new { status = "IN_PROGRESS", job_id = jobId, images }),
            OnlyWhileProcessing: true), cancellationToken);
    }

    private static bool IsValidEvidenceObjectKey(string? data, string objectKey, Guid jobId, Guid evidenceId, bool allowLegacyPatrol)
    {
        if (allowLegacyPatrol && objectKey == EvidenceObjectKey.LegacyPatrol(jobId, evidenceId)) return true;
        if (string.IsNullOrWhiteSpace(data)) return false;
        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            var timestamp = root.TryGetProperty("observed_at", out var observed) ? observed
                : root.TryGetProperty("observed_at_utc", out var utc) ? utc : default;
            return timestamp.ValueKind == JsonValueKind.String && timestamp.TryGetDateTimeOffset(out var time)
                && objectKey == EvidenceObjectKey.ForDate(jobId, evidenceId, time);
        }
        catch (JsonException) { return false; }
    }

    private static string? NormalizeEvidenceType(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "OBSERVATION" or "OBSTACLE" => "OBSERVATION",
        "ENDPOINT_CAPTURE" => "ENDPOINT_CAPTURE",
        _ => null
    };

    private static bool IsJpeg(byte[] image) => image.Length >= 3
        && image[0] == 0xff && image[1] == 0xd8 && image[2] == 0xff;

    private static bool HasEvidenceId(string? data, Guid evidenceId)
    {
        if (string.IsNullOrWhiteSpace(data)) return false;
        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            var property = root.TryGetProperty("evidence_id", out var evidence)
                ? evidence
                : root.TryGetProperty("observation_id", out var observation) ? observation : default;
            return property.ValueKind == JsonValueKind.String
                && Guid.TryParse(property.GetString(), out var parsed) && parsed == evidenceId;
        }
        catch (JsonException) { return false; }
    }

    private static string? ReadObjectKey(string? data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        try
        {
            using var document = JsonDocument.Parse(data);
            return document.RootElement.TryGetProperty("object_key", out var key)
                && key.ValueKind == JsonValueKind.String ? key.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string DefaultPatrolSeverity(string? category) => category switch
    {
        "OBSTACLE" or "FALLEN_BOOK" => "HIGH",
        _ => "MEDIUM"
    };

    private static string NormalizePatrolSeverity(string? severity, string? category)
    {
        var normalized = severity?.Trim().ToUpperInvariant();
        return normalized is "LOW" or "MEDIUM" or "HIGH" or "CRITICAL"
            ? normalized
            : DefaultPatrolSeverity(category);
    }

    private static string PatrolObservationMessage(string category) => category switch
    {
        "OBSTACLE" => "Robot phát hiện vật cản trên lộ trình tuần tra.",
        "FALLEN_BOOK" => "Robot phát hiện sách bị đổ.",
        _ => "Robot phát hiện bất thường trong lượt tuần tra."
    };

    private static string ReadObservationCategory(JsonElement observation)
    {
        var candidate = observation.ValueKind == JsonValueKind.Object
            ? observation.TryGetProperty("category", out var category) ? category
                : observation.TryGetProperty("type", out var type) ? type : default
            : observation;
        var normalized = candidate.ValueKind == JsonValueKind.String
            ? candidate.GetString()?.Trim().Replace(' ', '_').Replace('-', '_').ToUpperInvariant()
            : "OTHER_WARNING";
        return normalized switch
        {
            "FALLEN_BOOK" or "BOOK_FALLEN" => "FALLEN_BOOK",
            "OBSTACLE" or "UNKNOWN_OBSTACLE" => "OBSTACLE",
            "WARNING" => "WARNING",
            _ => "OTHER_WARNING"
        };
    }
}

public sealed class PatrolEvidenceUploadUrlRequest
{
    public Guid JobId { get; init; }
    public Guid EvidenceId { get; init; }
    public string ContentType { get; init; } = "image/jpeg";
    public DateTimeOffset? ObservedAtUtc { get; init; }
}

public sealed class PatrolEvidenceRequest
{
    public Guid JobId { get; init; }
    public string? PathId { get; init; }
    public Guid EvidenceId { get; init; }
    public Guid ObservationId { get; init; }
    public string EvidenceType { get; init; } = "OBSERVATION";
    public int? Sequence { get; init; }
    public Guid? EndpointId { get; init; }
    public string? EndpointName { get; init; }
    public string? Category { get; init; }
    public string? Severity { get; init; }
    public string? ObjectLabel { get; init; }
    public double? Confidence { get; init; }
    public string[]? SensorSources { get; init; }
    public JsonElement? RobotPose { get; init; }
    public string? ClassificationError { get; init; }
    public DateTimeOffset ObservedAtUtc { get; init; }
    public string? ObjectKey { get; init; }
    public string? ImageBase64 { get; init; }
    public string? UploadStatus { get; init; }
    public string? Message { get; init; }
    public bool NotifyLibrarian { get; init; } = true;
}

public sealed record InventoryVisualCheckRequest(Guid JobId,
    Guid ShelfId, string ShelfCode, string Status, string? Message);

public sealed record InventoryEvidenceRequest(Guid JobId,
    Guid ShelfId, string ShelfCode, Guid ObservationId, double Confidence, double TiltDegrees,
    DateTimeOffset ObservedAtUtc, string ImageBase64);
