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

/// <summary>Dữ liệu hỗ trợ workflow, gồm fixture Gazebo, kiểm kê sách và báo cáo tuần tra.</summary>
/// <remarks>Kết quả của runtime SIM được giữ tạm thời; dữ liệu runtime REAL được ghi vào database.</remarks>
[ApiController]
[Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
[Route("api/workflow-data")]
public sealed class WorkflowDataController(
    IWorkflowDataService dataService,
    IBookGuidanceService bookGuidance,
    IPatrolNotificationPublisher patrolNotifications,
    IInventoryWorkflowRepository inventoryRepository,
    IPatrolEvidenceStorage patrolEvidenceStorage,
    IConfiguration configuration,
    ILogger<WorkflowDataController> logger) : ControllerBase
{
    private static readonly SemaphoreSlim PatrolEvidenceLock = new(1, 1);
    private static readonly SemaphoreSlim InventoryEvidenceLock = new(1, 1);
    private static readonly SemaphoreSlim InventoryVisualCheckLock = new(1, 1);
    private static readonly Guid SimulationBookId = Guid.Parse("26000000-0000-0000-0000-000000000001");
    private static readonly Guid SimulationBookItemId = Guid.Parse("26000000-0000-0000-0000-000000000002");
    private static readonly Guid SimulationFacilityId = Guid.Parse("26000000-0000-0000-0000-000000000003");
    private static readonly IReadOnlyDictionary<string, string> SimulationBarcodes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["BOOK-123"] = "A3",
            ["BOOK-456"] = "B1"
        };

    /// <summary>Tìm sách trong bộ dữ liệu fixture dành riêng cho Gazebo.</summary>
    [HttpGet("simulation/books/search")]
    [AllowAnonymous]
    public async Task<IActionResult> SearchSimulationBooks([FromQuery] string? query, CancellationToken cancellationToken)
    {
        var fixture = new { bookId = SimulationBookId, isbn = "SIM-9780000000001", title = "Robotics and Library Technology", author = "LiBot Simulation", classification = "Simulation fixture", availableCopies = 1, image = (string?)null };
        var term = query?.Trim();
        var catalog = await bookGuidance.SearchAsync(query, null, "FUZZY", 1, 20, cancellationToken);
        var books = catalog.Books
            .Where(book => book.AvailableCopies > 0)
            .Cast<object>()
            .ToList();
        var fixtureMatches = string.IsNullOrEmpty(term)
            || fixture.title.Contains(term, StringComparison.OrdinalIgnoreCase)
            || fixture.author.Contains(term, StringComparison.OrdinalIgnoreCase);
        if (fixtureMatches) books.Add(fixture);
        return Ok(new
        {
            books,
            page = 1,
            pageSize = books.Count,
            totalCount = books.Count,
            totalPages = books.Count == 0 ? 0 : 1
        });
    }

    /// <summary>Lấy chi tiết sách mô phỏng và gắn vị trí kệ trong map Gazebo.</summary>
    [HttpGet("simulation/books/{bookId:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetSimulationBook(Guid bookId, CancellationToken cancellationToken)
    {
        var endpoint = await dataService.GetSimulationEndpointAsync(cancellationToken);
        if (endpoint is null) return Conflict(new { message = "Simulation shelf endpoint A3 is not configured." });

        if (bookId != SimulationBookId)
        {
            var book = await bookGuidance.GetBookAsync(bookId, cancellationToken);
            if (book is null) return NotFound();

            var simulationEndpoint = new NavigationEndpoint(
                endpoint.Id,
                endpoint.MapId,
                endpoint.Name,
                endpoint.X,
                endpoint.Y,
                Math.PI);
            var simulationItems = book.BookItems.Select(item =>
            {
                var location = item.Location;
                var simulationLocation = location is null
                    ? new BookLocation(
                        Guid.Empty, "Simulation floor", 1, Guid.Empty, "A", "Aisle A",
                        Guid.Empty, "A3", "Technology shelf A3", Guid.Empty, 2, simulationEndpoint)
                    : location with
                    {
                        Floor = "Simulation floor",
                        FloorNumber = 1,
                        Aisle = "A",
                        AisleName = "Aisle A",
                        Shelf = "A3",
                        ShelfName = "Technology shelf A3",
                        ShelfLevel = 2,
                        Endpoint = simulationEndpoint
                    };
                return item with { Location = simulationLocation };
            }).ToList();

            return Ok(book with { BookItems = simulationItems });
        }

        return Ok(new
        {
            bookId = SimulationBookId,
            isbn = "SIM-9780000000001",
            title = "Robotics and Library Technology",
            author = "LiBot Simulation",
            classification = "Simulation fixture",
            actions = new[] { "VIEW_LOCATION", "START_GUIDANCE" },
            bookItems = new[] { new
            {
                id = SimulationBookItemId,
                barcode = "BOOK-123",
                status = "Available",
                location = new
                {
                    floor = "Simulation floor",
                    aisle = "A",
                    shelf = "A3",
                    shelfLevel = 2,
                    endpoint = new
                    {
                        endpointId = endpoint.Id,
                        endpoint.Name,
                        x = endpoint.X,
                        y = endpoint.Y,
                        theta = Math.PI
                    }
                }
            } }
        });
    }

    /// <summary>Tìm địa điểm trong bộ dữ liệu fixture Gazebo.</summary>
    [HttpGet("simulation/facilities/search")]
    [AllowAnonymous]
    public async Task<IActionResult> SearchSimulationFacilities([FromQuery] string? query, CancellationToken cancellationToken)
    {
        var endpoint = await dataService.GetSimulationEndpointAsync(cancellationToken);
        if (endpoint is null) return Conflict(new { message = "Simulation point of interest is not configured." });
        var mapName = (await dataService.GetMapAsync(endpoint.MapId, cancellationToken))?.Name ?? "Simulation map";
        var fixture = new { facilityId = SimulationFacilityId, name = "Information desk (simulation)", type = "SERVICE", mapId = endpoint.MapId, mapName };
        var term = query?.Trim();
        var facilities = string.IsNullOrEmpty(term) || fixture.name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || "information help desk service".Contains(term, StringComparison.OrdinalIgnoreCase)
            ? new[] { fixture } : Array.Empty<object>();
        // Keep the simulation usable when an admin enters a search term outside the fixture vocabulary.
        if (facilities.Length == 0) facilities = [fixture];
        return Ok(new { facilities });
    }

    /// <summary>Lấy vị trí chi tiết của địa điểm mô phỏng.</summary>
    [HttpGet("simulation/facilities/{facilityId:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetSimulationFacility(Guid facilityId, CancellationToken cancellationToken)
    {
        if (facilityId != SimulationFacilityId) return NotFound();
        var endpoint = await dataService.GetSimulationEndpointAsync(cancellationToken);
        if (endpoint is null) return Conflict(new { message = "Simulation point of interest is not configured." });
        var map = await dataService.GetMapAsync(endpoint.MapId, cancellationToken);
        if (map is null) return Conflict(new { message = "Simulation map is not configured." });
        return Ok(new
        {
            facilityId = SimulationFacilityId,
            name = "Information desk (simulation)",
            type = "SERVICE",
            description = "Fixture used only by the Gazebo runtime.",
            actions = new[] { "VIEW_LOCATION" },
            location = new
            {
                mapId = map.Id,
                mapName = map.Name,
                mapWidth = map.Width,
                mapHeight = map.Height,
                endpoint = new { endpointId = endpoint.Id, endpoint.Name, x = endpoint.X, y = endpoint.Y, theta = endpoint.Theta }
            }
        });
    }

    /// <summary>Ghi nhận một barcode đã quét trong nhiệm vụ kiểm kê.</summary>
    [HttpPost("inventory/scan")]
    [AllowAnonymous]
    public async Task<IActionResult> RecordInventoryScan(InventoryScanRequest request, CancellationToken cancellationToken)
    {
        if (request.JobId == Guid.Empty || string.IsNullOrWhiteSpace(request.Code))
            return BadRequest(new { message = "jobId and qrCode are required." });
        var task = await dataService.GetJobAsync(request.JobId, cancellationToken);
        var execution_mode = task?.ExecutionMode ?? request.ExecutionMode;
        if (task is null && !IsActiveSimulation(request.JobId, execution_mode))
            return NotFound(new { message = "Job task not found." });
        if (task is not null && !MatchesRuntime(execution_mode, request.ExecutionMode))
            return Conflict(new { message = "Runtime does not match the job." });
        if (string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase)
            && !IsActiveSimulation(request.JobId, execution_mode))
            return Conflict(new { message = "No active in-memory simulation exists for this job." });

        var barcode = request.Code!.Trim();
        if (execution_mode == "real" && string.IsNullOrWhiteSpace(request.ShelfCode))
            return BadRequest(new { message = "shelfCode is required for a physical inventory scan." });
        if (request.LevelNumber is not null and not (1 or 2))
            return BadRequest(new { message = "levelNumber must be 1 or 2." });
        var shelfLevelId = execution_mode == "sim" ? null : await dataService.ResolveShelfLevelAsync(request.ShelfCode, request.LevelNumber, cancellationToken);
        if (execution_mode == "real" && shelfLevelId is null)
            return BadRequest(new { message = $"No active shelf level was found for shelf '{request.ShelfCode}'." });
        var item = execution_mode == "sim" ? null : await dataService.GetInventoryBookAsync(barcode, cancellationToken);
        string? fixtureShelf = null;
        var fixtureKnown = execution_mode == "sim" && SimulationBarcodes.TryGetValue(barcode, out fixtureShelf);
        var known = execution_mode == "sim" ? fixtureKnown : item is not null;
        var expectedShelfLevelId = item?.ExpectedShelfLevelId;
        var expectedShelfCode = execution_mode == "sim" ? (fixtureKnown ? fixtureShelf : null) : null;
        var misplaced = execution_mode == "sim"
            ? fixtureKnown && !string.Equals(fixtureShelf, request.ShelfCode, StringComparison.OrdinalIgnoreCase)
            : known && shelfLevelId is Guid scannedShelf && expectedShelfLevelId is Guid expected && scannedShelf != expected;
        if (expectedShelfLevelId is not null) expectedShelfCode = item?.ExpectedShelfCode;

        if (execution_mode == "real" && item is not null)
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
            execution_mode = execution_mode,
            scannedAt = DateTime.UtcNow
        };
        if (string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase))
        {
            SimulationWorkflowDataStore.AddInventoryScan(request.JobId, scan);
            return Ok(scan);
        }
        await dataService.AppendJobStepDataAsync(request.JobId, "INVENTORY_SCAN", JsonSerializer.Serialize(scan), cancellationToken);
        return Ok(scan);
    }

    /// <summary>Lấy các barcode đã quét trong nhiệm vụ kiểm kê đang chạy hoặc đã hoàn tất.</summary>
    [HttpGet("inventory/scans/{jobId:guid}")]
    public async Task<IActionResult> GetInventoryScans(
        Guid jobId,
        [FromQuery(Name = "execution_mode")] string? execution_mode,
        CancellationToken cancellationToken)
    {
        var task = await dataService.GetJobAsync(jobId, cancellationToken);
        execution_mode = task?.ExecutionMode ?? (string.IsNullOrWhiteSpace(execution_mode) ? "sim" : execution_mode.Trim());
        if (task is null && !IsActiveSimulation(jobId, execution_mode))
            return NotFound(new { message = "Job task not found." });
        if (task is not null && !MatchesRuntime(task.ExecutionMode, execution_mode))
            return Conflict(new { message = "Runtime does not match the job." });

        var isSimulation = string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase);
        var scanData = isSimulation
            ? SimulationWorkflowDataStore.GetInventoryScans(jobId)
                .Select(scan => scan.GetRawText())
                .Concat(InventoryWorkflowRuntimeStore.GetScans(jobId))
                .ToArray()
            : await dataService.GetJobEventDataAsync(jobId, "INVENTORY_SCAN", cancellationToken);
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
                        execution_mode = execution_mode,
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
            || string.IsNullOrWhiteSpace(request.ExecutionMode) || request.ScannedAt == default)
            return BadRequest(new { message = "jobId, execution_mode, barcode and scannedAt are required." });
        if (!string.Equals(request.IssueType?.Trim(), "MISPLACED", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Only issueType MISPLACED is supported." });

        var task = await dataService.GetJobAsync(request.JobId, cancellationToken);
        var execution_mode = task?.ExecutionMode ?? request.ExecutionMode;
        if (task is null && !IsActiveSimulation(request.JobId, execution_mode))
            return NotFound(new { message = "Job task not found." });
        if (task is not null && !MatchesRuntime(execution_mode, request.ExecutionMode))
            return Conflict(new { message = "Runtime does not match the job." });
        if (string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase)
            && !IsActiveSimulation(request.JobId, execution_mode))
            return Conflict(new { message = "No active in-memory simulation exists for this job." });

        var scanEvents = string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase)
            ? SimulationWorkflowDataStore.GetInventoryScans(request.JobId).Select(scan => scan.GetRawText()).ToArray()
            : await dataService.GetJobEventDataAsync(request.JobId, "INVENTORY_SCAN", cancellationToken);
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

        var existingIssues = string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase)
            ? SimulationWorkflowDataStore.GetInventoryIssues(request.JobId).Select(issue => issue.GetRawText()).ToArray()
            : await dataService.GetJobEventDataAsync(request.JobId, "INVENTORY_ISSUE", cancellationToken);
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
            execution_mode = execution_mode,
            barcode = request.Barcode.Trim(),
            actualShelfCode = matchingScan.TryGetProperty("shelfCode", out var shelfCode) ? shelfCode.GetString() : null,
            expectedShelfCode = matchingScan.TryGetProperty("expectedShelfCode", out var expectedShelfCode) ? expectedShelfCode.GetString() : null,
            scannedAt = request.ScannedAt.ToUniversalTime(),
            createdAtUtc = DateTime.UtcNow
        };
        if (string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase))
            SimulationWorkflowDataStore.AddInventoryIssue(request.JobId, issueRecord);
        else
            await dataService.AppendJobStepDataAsync(request.JobId, "INVENTORY_ISSUE", JsonSerializer.Serialize(issueRecord), cancellationToken);

        return StatusCode(StatusCodes.Status201Created, issueRecord);
    }

    /// <summary>Tổng hợp các lượt quét và lưu/trả báo cáo kiểm kê.</summary>
    [HttpPost("inventory/reports")]
    [AllowAnonymous]
    public async Task<IActionResult> FinalizeInventory(InventoryFinalizeRequest request, CancellationToken cancellationToken)
    {
        var task = await dataService.GetJobAsync(request.JobId, cancellationToken);
        var execution_mode = task?.ExecutionMode ?? request.ExecutionMode;
        if (task is null && !IsActiveSimulation(request.JobId, execution_mode))
            return NotFound(new { message = "Job task not found." });
        if (task is not null && !MatchesRuntime(execution_mode, request.ExecutionMode))
            return Conflict(new { message = "Runtime does not match the job." });
        if (string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase)
            && !IsActiveSimulation(request.JobId, execution_mode))
            return Conflict(new { message = "No active in-memory simulation exists for this job." });

        if (string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase))
        {
            var scans = SimulationWorkflowDataStore.GetInventoryScans(request.JobId);
            var barcodes = scans
                .Where(scan => scan.TryGetProperty("barcode", out var value) && value.ValueKind == JsonValueKind.String)
                .Select(scan => scan.GetProperty("barcode").GetString()!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var simulationMisplacedCount = scans.Count(scan => scan.TryGetProperty("misplaced", out var value) && value.ValueKind == JsonValueKind.True);
            var simulationReportType = string.IsNullOrWhiteSpace(request.ReportType) ? "INVENTORY" : request.ReportType.Trim().ToUpperInvariant();
            return Ok(new
            {
                reportId = Guid.NewGuid(),
                reportType = $"SIMULATION_{simulationReportType}",
                execution_mode = execution_mode,
                totalBooksScanned = barcodes.Count,
                totalMisplaced = simulationMisplacedCount,
                totalMissing = 0
            });
        }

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
        if (execution_mode == "real" && scannedShelfLevels.Count > 0)
        {
            var shelfLevelIds = scannedShelfLevels.ToArray();
            var barcodeArray = scannedBarcodes.ToArray();
            missingCount = await dataService.CountMissingBooksAsync(shelfLevelIds, barcodeArray, cancellationToken);
        }

        var reportType = string.IsNullOrWhiteSpace(request.ReportType) ? "INVENTORY" : request.ReportType.Trim().ToUpperInvariant();
        var storedReportType = reportType;
        var eventData = JsonSerializer.Serialize(new
        {
            execution_mode = execution_mode,
            totalBooksScanned = scannedBarcodes.Count,
            totalMisplaced = misplacedCount,
            totalMissing = missingCount
        });
        var reportId = await dataService.SaveInventoryReportAsync(request.JobId,
            request.ScopeType ?? "SHELF", scannedBarcodes.Count, Math.Max(0, scannedBarcodes.Count - misplacedCount),
            misplacedCount, missingCount, eventData, cancellationToken);
        return Ok(new { reportId, reportType = storedReportType, execution_mode = execution_mode,
            totalBooksScanned = scannedBarcodes.Count, totalMisplaced = misplacedCount, totalMissing = missingCount });
    }

    /// <summary>Lưu trạng thái kiểm tra hình ảnh cho một kệ trong nhiệm vụ kiểm kê.</summary>
    [HttpPost("inventory/visual-checks")]
    [AllowAnonymous]
    public async Task<IActionResult> RecordInventoryVisualCheck(
        InventoryVisualCheckRequest request,
        CancellationToken cancellationToken)
    {
        var status = request.Status?.Trim().ToUpperInvariant();
        if (request.JobId == Guid.Empty || request.ShelfId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.ShelfCode)
            || !string.Equals(request.ExecutionMode, "real", StringComparison.OrdinalIgnoreCase)
            || status is not ("COMPLETED" or "PARTIAL" or "UNAVAILABLE"))
            return BadRequest(new { message = "Invalid inventory visual-check status." });

        var job = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (job is null) return NotFound(new { message = "Job task not found." });
        if (!MatchesRuntime(job.ExecutionMode, request.ExecutionMode))
            return Conflict(new { message = "Runtime does not match the job." });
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
            || !string.Equals(request.ExecutionMode, "real", StringComparison.OrdinalIgnoreCase)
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
        if (!MatchesRuntime(job.ExecutionMode, request.ExecutionMode))
            return Conflict(new { message = "Runtime does not match the job." });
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
            || !string.Equals(request.ExecutionMode, "real", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(request.ContentType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Invalid patrol image upload request." });

        var job = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (job is null) return NotFound(new { message = "Job task not found." });
        if (!MatchesRuntime(job.ExecutionMode, request.ExecutionMode))
            return Conflict(new { message = "Runtime does not match the job." });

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
            || !string.Equals(request.ExecutionMode, "real", StringComparison.OrdinalIgnoreCase)
            || request.ObservedAtUtc == default
            || (evidenceType == "OBSERVATION" && (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(request.PathId)))
            || (request.ImageBase64?.Length ?? 0) > 8_500_000)
            return BadRequest(new { message = "Invalid patrol evidence." });
        var job = await dataService.GetJobAsync(request.JobId, cancellationToken);
        if (job is null) return NotFound(new { message = "Job task not found." });
        if (!MatchesRuntime(job.ExecutionMode, request.ExecutionMode))
            return Conflict(new { message = "Runtime does not match the job." });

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
                ? legacyKey : EvidenceObjectKey.ForDate(request.JobId, evidenceId, request.ObservedAtUtc);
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
                image_url = uploadStatus == "UPLOADED"
                    ? $"{Request.Scheme}://{Request.Host}/api/workflow-data/patrol/evidence/{evidenceId}/image?jobId={request.JobId}"
                    : null,
                content_type = uploadStatus == "UPLOADED" ? "image/jpeg" : null,
                size_bytes = imageSize
            });
            await dataService.AppendJobStepDataAsync(request.JobId, eventType, data, cancellationToken);
            await UpdatePatrolReportImagesAsync(request.JobId, cancellationToken);

            if (request.NotifyLibrarian && category is not null)
                await patrolNotifications.PublishPatrolObservationAsync(new PatrolObservationNotification(
                    request.JobId, evidenceId, request.ExecutionMode, category,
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

    /// <summary>Records a metadata-only simulated endpoint capture.</summary>
    [HttpPost("patrol/captures/simulation")]
    [AllowAnonymous]
    public IActionResult RecordSimulationPatrolCapture(PatrolSimulationCaptureRequest request)
    {
        if (request.JobId == Guid.Empty || request.EvidenceId == Guid.Empty || request.EndpointId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.PathId)
            || !IsActiveSimulation(request.JobId, "sim"))
            return BadRequest(new { message = "Invalid simulation patrol capture." });
        SimulationWorkflowDataStore.AddPatrolObservation(request.JobId, new
        {
            event_type = "PATROL_ENDPOINT_CAPTURE",
            evidence_id = request.EvidenceId,
            endpoint_id = request.EndpointId,
            endpoint_name = request.EndpointName,
            path_id = request.PathId,
            job_id = request.JobId,
            capture_status = "SIMULATED",
            observed_at = DateTime.UtcNow
        });
        return Ok(new { status = "SIMULATED", evidenceId = request.EvidenceId });
    }

    [HttpPost("patrol/observations")]
    [AllowAnonymous]
    public async Task<IActionResult> RecordPatrolObservation(PatrolObservationRequest request, CancellationToken cancellationToken)
    {
        var task = await dataService.GetJobAsync(request.JobId, cancellationToken);
        var execution_mode = task?.ExecutionMode ?? request.ExecutionMode;
        if (task is null && !IsActiveSimulation(request.JobId, execution_mode))
            return NotFound(new { message = "Job task not found." });
        if (task is not null && !MatchesRuntime(execution_mode, request.ExecutionMode))
            return Conflict(new { message = "Runtime does not match the job." });
        if (string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase)
            && !IsActiveSimulation(request.JobId, execution_mode))
            return Conflict(new { message = "No active in-memory simulation exists for this job." });
        if (request.Observation.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return BadRequest(new { message = "observation is required." });
        var category = ReadObservationCategory(request.Observation);
        var data = JsonSerializer.Serialize(new { category, observation = request.Observation, execution_mode, observedAt = DateTime.UtcNow });
        if (string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase))
        {
            SimulationWorkflowDataStore.AddPatrolCategory(request.JobId, category);
            return Ok(new { category, execution_mode });
        }
        await dataService.AppendJobStepDataAsync(request.JobId, "PATROL_OBSERVATION", data, cancellationToken);
        return Ok(new { category, execution_mode });
    }

    /// <summary>Tổng hợp quan sát và lưu/trả báo cáo tuần tra.</summary>
    [HttpPost("patrol/reports")]
    [AllowAnonymous]
    public async Task<IActionResult> FinalizePatrol(PatrolFinalizeRequest request, CancellationToken cancellationToken)
    {
        var task = await dataService.GetJobAsync(request.JobId, cancellationToken);
        var execution_mode = task?.ExecutionMode ?? request.ExecutionMode;
        if (task is null && !IsActiveSimulation(request.JobId, execution_mode))
            return NotFound(new { message = "Job task not found." });
        if (task is not null && !MatchesRuntime(execution_mode, request.ExecutionMode))
            return Conflict(new { message = "Runtime does not match the job." });
        if (string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase)
            && !IsActiveSimulation(request.JobId, execution_mode))
            return Conflict(new { message = "No active in-memory simulation exists for this job." });
        if (string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase))
        {
            var simulationReportId = Guid.NewGuid();
            var simulationReport = new { reportId = simulationReportId, status = "COMPLETED", images = Array.Empty<object>() };
            await patrolNotifications.PublishPatrolCompletedAsync(new PatrolCompletedNotification(
                request.JobId, simulationReportId, "SIMULATION_PATROL", execution_mode,
                0, 0, 0, 0,
                DateTime.UtcNow), cancellationToken);
            return Ok(simulationReport);
        }
        var images = await GetPatrolImagesAsync(request.JobId, cancellationToken);
        var reportData = JsonSerializer.Serialize(new { status = nameof(PatrolReportStatus.Complete), job_id = request.JobId, images });
        var completedAt = DateTime.UtcNow;
        var reportId = await dataService.SavePatrolReportAsync(request.JobId, new PatrolReportWriteData(
            PatrolReportStatus.Complete, reportData), cancellationToken);
        await patrolNotifications.PublishPatrolCompletedAsync(new PatrolCompletedNotification(
            request.JobId, reportId, "PATROL", execution_mode, images.Length, 0, 0, 0,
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
            JsonSerializer.Serialize(new { status = nameof(PatrolReportStatus.Process), job_id = jobId, images }),
            OnlyWhileProcessing: true), cancellationToken);
    }

    private static bool MatchesRuntime(string assignedRuntime, string requestedRuntime) =>
        string.Equals(assignedRuntime, requestedRuntime, StringComparison.OrdinalIgnoreCase);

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

    private static bool IsActiveSimulation(Guid jobId, string execution_mode) =>
        string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase)
        && SimulationExecutionStore.TryGetRuntime(jobId, out var assignedRuntime)
        && string.Equals(assignedRuntime, "sim", StringComparison.OrdinalIgnoreCase);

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
    [JsonPropertyName("execution_mode")]
    public string ExecutionMode { get; init; } = string.Empty;
    public Guid EvidenceId { get; init; }
    public string ContentType { get; init; } = "image/jpeg";
    public DateTimeOffset? ObservedAtUtc { get; init; }
}

public sealed class PatrolEvidenceRequest
{
    public Guid JobId { get; init; }
    [JsonPropertyName("execution_mode")]
    public string ExecutionMode { get; init; } = string.Empty;
    public string? PathId { get; init; }
    public Guid EvidenceId { get; init; }
    public Guid ObservationId { get; init; }
    public string EvidenceType { get; init; } = "OBSERVATION";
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

public sealed class PatrolSimulationCaptureRequest
{
    public Guid JobId { get; init; }
    public string PathId { get; init; } = string.Empty;
    public Guid EvidenceId { get; init; }
    public Guid EndpointId { get; init; }
    public string? EndpointName { get; init; }
}

public sealed record InventoryVisualCheckRequest(Guid JobId, [property: JsonPropertyName("execution_mode")] string ExecutionMode,
    Guid ShelfId, string ShelfCode, string Status, string? Message);

public sealed record InventoryEvidenceRequest(Guid JobId, [property: JsonPropertyName("execution_mode")] string ExecutionMode,
    Guid ShelfId, string ShelfCode, Guid ObservationId, double Confidence, double TiltDegrees,
    DateTimeOffset ObservedAtUtc, string ImageBase64);
