using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;

namespace LiBot.Infrastructure.Workflow;

public sealed class InventoryWorkflowService(IInventoryWorkflowRepository repository) : IInventoryWorkflowService
{
    private const string ScanEventType = "INVENTORY_SCAN";
    private const string VisualCheckEventType = "INVENTORY_VISUAL_CHECK";
    private const string TiltObservationEventType = "INVENTORY_TILT_OBSERVATION";
    private const string ReportReviewEventType = "INVENTORY_REPORT_REVIEW";
    private const string IdempotencyEventType = "INVENTORY_ACTION_IDEMPOTENCY";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ActionLocks = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> FinalizationLocks = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<InventoryWorkflowActionResponse> ExecuteAsync(
        InventoryWorkflowActionRequest request,
        bool simulation,
        CancellationToken cancellationToken)
    {
        var action = request.Action.Trim().ToUpperInvariant();
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            action + ":" + request.Payload.GetRawText())));
        var cacheKey = $"{request.JobId:N}:{request.IdempotencyKey.Trim()}";
        var gate = ActionLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var cached = await FindCachedActionAsync(request, simulation, cancellationToken);
            if (cached is not null)
            {
                if (!string.Equals(cached.Fingerprint, fingerprint, StringComparison.Ordinal))
                    throw new InvalidOperationException("idempotencyKey was already used with a different action or payload.");
                return cached.Response;
            }

            var (data, affectedRecords) = action switch
            {
                "RESOLVE_INVENTORY_SCOPE" => await ResolveScopeAsync(request.Payload, cancellationToken),
                "ADVANCE_INVENTORY_SCOPE" => AdvanceScope(request.Payload),
                "VERIFY_BOOK" => await VerifyBooksAsync(request, simulation, cancellationToken),
                "UPDATE_BOOK_ITEM_INVENTORY_STATUS" => await UpdateStatusesAsync(request.Payload, simulation, cancellationToken),
                "GENERATE_REPORT" => await GenerateReportAsync(request, simulation, cancellationToken),
                _ => throw new ArgumentException($"Unsupported inventory action '{action}'.")
            };

            var response = new InventoryWorkflowActionResponse("SUCCEEDED", data, Guid.NewGuid(), affectedRecords);
            await SaveCachedActionAsync(request, simulation, fingerprint, response, cancellationToken);
            return response;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<InventoryWorkflowReportResponse?> GetReportAsync(
        Guid jobId,
        string execution_mode,
        CancellationToken cancellationToken)
    {
        if (string.Equals(execution_mode, "sim", StringComparison.OrdinalIgnoreCase))
            return InventoryWorkflowRuntimeStore.GetReport<InventoryWorkflowReportResponse>(jobId);

        var record = await repository.GetInventoryReportAsync(jobId, cancellationToken);
        if (record is null) return null;
        using var document = JsonDocument.Parse(record.Data);
        var root = document.RootElement;
        var details = TryGet(root, "details", out var value) ? value.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
        var unknown = TryGet(root, "totalUnknown", out value) && value.TryGetInt32(out var count) ? count : 0;
        var visualStatus = ReadOptionalString(root, "visualCheckStatus") ?? "UNAVAILABLE";
        var leaningCount = TryGet(root, "totalLeaningBookDetections", out value) && value.TryGetInt32(out count) ? count : 0;

        var reviewEvents = await repository.GetJobEventDataAsync(jobId, ReportReviewEventType, cancellationToken);
        var latestReview = ReadLatestReview(reviewEvents);
        var mergedDetails = MergeReviewIntoDetails(details, latestReview);

        return new InventoryWorkflowReportResponse(record.ReportId, jobId, "INVENTORY", "real",
            record.TotalShelves, record.TotalBooksScanned, record.TotalAvailable, record.TotalMisplaced,
            record.TotalMissing, unknown, visualStatus, leaningCount, mergedDetails, record.CreatedAtUtc, record.ReportStatus);
    }

    public async Task<InventoryWorkflowReportResponse> FinalizeAsync(Guid jobId, string execution_mode, JsonElement scope,
        bool requireComplete, CancellationToken cancellationToken)
    {
        var gate = FinalizationLocks.GetOrAdd(jobId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var simulation = execution_mode.Equals("sim", StringComparison.OrdinalIgnoreCase);
            var targetShelves = ReadGuidArray(scope, "target_shelves", "targetShelves");
            if (requireComplete)
            {
                var events = await GetScansAsync(jobId, simulation, cancellationToken);
                var received = events.Select(json =>
                {
                    using var document = JsonDocument.Parse(json);
                    return ReadGuid(document.RootElement, "shelf_id", "shelfId");
                }).ToHashSet();
                if (targetShelves.Any(id => !received.Contains(id)))
                    throw new InvalidOperationException("Inventory results are incomplete for the selected shelves.");
            }
            var request = new InventoryWorkflowActionRequest(jobId, execution_mode, "GENERATE_REPORT", scope, "finalize");
            var (report, _) = await GenerateReportAsync(request, simulation, cancellationToken);
            var result = (InventoryWorkflowReportResponse)report with { ReportStatus = requireComplete ? "Complete" : "PartiallyCompleted" };
            if (simulation) InventoryWorkflowRuntimeStore.SetReport(jobId, result);
            return result;
        }
        finally { gate.Release(); }
    }

    public async Task<InventoryWorkflowReportResponse> InitializeSimulationAsync(Guid jobId, JsonElement scope,
        CancellationToken cancellationToken)
    {
        var request = new InventoryWorkflowActionRequest(jobId, "sim", "GENERATE_REPORT", scope, "initialize");
        var (report, _) = await GenerateReportAsync(request, true, cancellationToken);
        return (InventoryWorkflowReportResponse)report;
    }

    public async Task<InventoryReportReviewResult> ReviewReportAsync(
        Guid jobId,
        bool accept,
        string reviewedBy,
        string? note,
        CancellationToken cancellationToken)
    {
        var record = await repository.GetInventoryReportAsync(jobId, cancellationToken)
            ?? throw new KeyNotFoundException("No inventory report exists for this job.");

        var reviewEvents = await repository.GetJobEventDataAsync(jobId, ReportReviewEventType, cancellationToken);
        var existingReview = ReadLatestReview(reviewEvents);
        if (existingReview is not null && string.Equals(existingReview.Status, "ACCEPTED", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Inventory report has already been accepted.");

        var appliedUpdates = 0;
        if (accept)
        {
            using var doc = JsonDocument.Parse(record.Data);
            if (TryGet(doc.RootElement, new[] { "pendingBookUpdates", "pending_book_updates" }, out var pendingEl)
                && pendingEl.ValueKind == JsonValueKind.Array)
            {
                var updates = new List<InventoryBookItemUpdate>();
                foreach (var item in pendingEl.EnumerateArray())
                {
                    var bookId = ReadGuid(item, "bookItemId", "book_item_id");
                    var actualLevelId = ReadOptionalGuid(item, "actualShelfLevelId", "actual_shelf_level_id");
                    var status = ReadOptionalString(item, "status");
                    updates.Add(new InventoryBookItemUpdate(bookId, actualLevelId, status));
                }
                if (updates.Count > 0)
                    appliedUpdates = await repository.UpdateBookItemsAsync(updates, cancellationToken);
            }
        }

        var statusValue = accept ? "ACCEPTED" : "REJECTED";
        var reviewedAt = DateTimeOffset.UtcNow;
        var reviewPayload = JsonSerializer.Serialize(new
        {
            status = statusValue,
            reviewedBy,
            reviewedAtUtc = reviewedAt,
            appliedUpdates,
            note
        });
        await repository.AppendJobStepDataAsync(jobId, ReportReviewEventType, reviewPayload, cancellationToken);
        return new InventoryReportReviewResult(jobId, statusValue, reviewedBy, reviewedAt, appliedUpdates, note);
    }

    private async Task<(object Data, int AffectedRecords)> ResolveScopeAsync(
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        var floorId = ReadGuid(payload, "floor_id", "floorId");
        var mapId = ReadOptionalGuid(payload, "map_id", "mapId");
        var shelfIds = ReadGuidArray(payload, "target_shelves", "targetShelves");
        var shelves = await repository.ResolveScopeAsync(floorId, mapId, shelfIds, cancellationToken);
        return (new { shelves }, shelves.Count);
    }

    private static (object Data, int AffectedRecords) AdvanceScope(JsonElement payload)
    {
        var shelvesElement = ReadRequired(payload, "shelves", "target_shelves", "targetShelves");
        var shelves = JsonSerializer.Deserialize<InventoryShelfScopeRecord[]>(shelvesElement.GetRawText(), JsonOptions)
            ?? Array.Empty<InventoryShelfScopeRecord>();
        var currentIndex = ReadOptionalInt(payload, -1, "current_shelf_index", "currentShelfIndex");
        var nextIndex = currentIndex + 1;
        var hasNext = nextIndex >= 0 && nextIndex < shelves.Length;
        return (new
        {
            current_shelf_index = hasNext ? nextIndex : currentIndex,
            current_shelf = hasNext ? shelves[nextIndex] : null,
            has_next = hasNext
        }, hasNext ? 1 : 0);
    }

    private async Task<(object Data, int AffectedRecords)> VerifyBooksAsync(
        InventoryWorkflowActionRequest request,
        bool simulation,
        CancellationToken cancellationToken)
    {
        var payload = request.Payload;
        var shelfId = ReadGuid(payload, "shelf_id", "shelfId");
        var isNewContract = await repository.GetJobShelfSnapshotAsync(request.JobId, cancellationToken) is not null;
        if (isNewContract && !await repository.IsShelfInJobScopeAsync(request.JobId, shelfId, cancellationToken))
            throw new InvalidOperationException("The scanned shelf is outside the inventory job scope.");
        var shelf = await repository.GetShelfScopeAsync(shelfId, cancellationToken)
            ?? throw new KeyNotFoundException("The inventory shelf or its navigation endpoint was not found.");
        var scans = ReadScanItems(payload);
        var levelByNumber = shelf.Levels.ToDictionary(item => item.LevelNumber, item => item.Id);
        if (levelByNumber.Count != 2 || !levelByNumber.ContainsKey(1) || !levelByNumber.ContainsKey(2))
            throw new InvalidOperationException($"Shelf '{shelf.ShelfCode}' must have exactly levels 1 and 2 configured.");
        if (scans.Any(item => string.IsNullOrWhiteSpace(item.QrCode) || !levelByNumber.ContainsKey(item.LevelNumber)))
            throw new ArgumentException("Each scanned item must contain a QR code and a valid shelf level.");

        var codes = scans.Select(item => item.QrCode.Trim()).Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var books = await repository.GetBookItemsAsync(shelf.Levels.Select(item => item.Id).ToArray(), codes, cancellationToken);
        var booksByCode = books.GroupBy(item => item.QrCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var verified = new List<VerifiedInventoryBookItem>();
        var updates = new List<InventoryBookItemUpdate>();
        var issueDetected = false;

        foreach (var group in scans.Where(item => !string.IsNullOrWhiteSpace(item.QrCode))
                     .GroupBy(item => item.QrCode.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var actualLevelId = levelByNumber[group.First().LevelNumber];

            if (!booksByCode.TryGetValue(group.Key, out var book))
            {
                issueDetected = true;
                verified.Add(new VerifiedInventoryBookItem(null, group.Key, null, actualLevelId, "UNKNOWN", false, false, false));
                continue;
            }

            var misplaced = book.ExpectedShelfLevelId != actualLevelId;
            var status = misplaced ? "MISPLACED" : "AVAILABLE";
            issueDetected |= misplaced;
            verified.Add(new VerifiedInventoryBookItem(book.Id, group.Key, book.ExpectedShelfLevelId,
                actualLevelId, status, true, misplaced, false));
            if (!simulation)
                updates.Add(new InventoryBookItemUpdate(book.Id, actualLevelId, misplaced ? "Misplaced" : "Available"));
        }

        var applyImmediately = isNewContract || (TryGet(payload, "apply_immediately", out var applyEl)
            && applyEl.ValueKind == JsonValueKind.True);
        var affected = !isNewContract && applyImmediately && updates.Count > 0
            ? await repository.UpdateBookItemsAsync(updates, cancellationToken)
            : 0;
        var missingQrBooks = TryGet(request.Payload, "missing_qr_books", out var missingQrEl) && missingQrEl.ValueKind == JsonValueKind.Array
            ? missingQrEl.Clone()
            : JsonDocument.Parse("[]").RootElement.Clone();
        var scanEvent = new
        {
            job_id = request.JobId,
            idempotency_key = isNewContract ? request.IdempotencyKey.Trim() : null,
            request_fingerprint = isNewContract ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                request.Action.Trim().ToUpperInvariant() + ":" + request.Payload.GetRawText()))) : null,
            shelf_id = shelf.ShelfId,
            shelf_code = shelf.ShelfCode,
            scanned_items = scans,
            missing_qr_books = missingQrBooks,
            verified_book_items = verified,
            scanned_at = DateTime.UtcNow
        };
        if (simulation)
            InventoryWorkflowRuntimeStore.AddScan(request.JobId, scanEvent);
        else if (isNewContract)
            affected = await repository.SaveShelfScanAndUpdateAsync(request.JobId, JsonSerializer.Serialize(scanEvent),
                verified, scans, updates, cancellationToken);
        else
            await repository.SaveShelfScanAsync(request.JobId, JsonSerializer.Serialize(scanEvent), verified, scans, cancellationToken);

        return (new
        {
            verified_book_items = verified,
            verification_status = issueDetected ? "ISSUES_DETECTED" : "VERIFIED",
            issue_detected = issueDetected,
            scanned_count = codes.Length
        }, affected);
    }

    private async Task<(object Data, int AffectedRecords)> UpdateStatusesAsync(
        JsonElement payload,
        bool simulation,
        CancellationToken cancellationToken)
    {
        var items = ReadVerifiedItems(payload);
        var updates = items.Where(item => item.BookItemId.HasValue && item.Known
                && item.Status is "MISPLACED" or "MISSING")
            .Select(item => new InventoryBookItemUpdate(
                item.BookItemId!.Value,
                item.ActualShelfLevelId,
                item.Missing ? "Missing" : "Misplaced"))
            .ToArray();
        var applyImmediately = TryGet(payload, "apply_immediately", out var applyEl)
            && applyEl.ValueKind == JsonValueKind.True;
        var affected = simulation || !applyImmediately || updates.Length == 0
            ? 0
            : await repository.UpdateBookItemsAsync(updates, cancellationToken);
        return (new { updated_book_items = updates.Length, pending_review = !applyImmediately, update_status = true, update_location = true }, affected);
    }

    private async Task<(object Data, int AffectedRecords)> GenerateReportAsync(
        InventoryWorkflowActionRequest request,
        bool simulation,
        CancellationToken cancellationToken)
    {
        var payload = request.Payload;
        var floorId = ReadGuid(payload, "floor_id", "floorId");
        var mapId = ReadOptionalGuid(payload, "map_id", "mapId");
        var shelfIds = ReadGuidArray(payload, "target_shelves", "targetShelves");
        var snapshot = await repository.GetJobShelfSnapshotAsync(request.JobId, cancellationToken);
        var shelves = snapshot ?? await repository.ResolveScopeAsync(floorId, mapId, shelfIds, cancellationToken);
        if (snapshot is not null && !snapshot.Select(item => item.ShelfId).ToHashSet().SetEquals(shelfIds))
            throw new InvalidOperationException("Stored shelf snapshot does not match the job scope.");
        var scans = await GetScansAsync(request.JobId, simulation, cancellationToken);
        IReadOnlyList<string?> visualCheckEvents = simulation
            ? Array.Empty<string?>()
            : await repository.GetJobEventDataAsync(request.JobId, VisualCheckEventType, cancellationToken);
        IReadOnlyList<string?> tiltObservationEvents = simulation
            ? Array.Empty<string?>()
            : await repository.GetJobEventDataAsync(request.JobId, TiltObservationEventType, cancellationToken);
        var flattenedScans = FlattenScans(scans, shelves);
        var scannedShelfIds = scans.Select(json =>
        {
            using var scan = JsonDocument.Parse(json);
            return ReadGuid(scan.RootElement, "shelf_id", "shelfId");
        }).ToHashSet();
        var scopeComplete = shelves.All(shelf => scannedShelfIds.Contains(shelf.ShelfId));
        var shelfIdsInScope = shelves.Select(item => item.ShelfId).ToHashSet();
        var visualChecks = ReadVisualChecks(visualCheckEvents, request.JobId.ToString(), shelfIdsInScope);
        var leaningObservations = ReadTiltObservations(tiltObservationEvents, request.JobId.ToString(), shelfIdsInScope);
        var visualStatusByShelf = shelves.ToDictionary(
            shelf => shelf.ShelfId,
            shelf => simulation
                ? "NOT_RUN"
                : visualChecks.GetValueOrDefault(shelf.ShelfId,
                    leaningObservations.Any(item => item.ShelfId == shelf.ShelfId) ? "PARTIAL" : "UNAVAILABLE"));
        var visualCheckStatus = simulation
            ? "NOT_RUN"
            : visualStatusByShelf.Values.All(status => status == "COMPLETED")
                ? "COMPLETED"
                : visualStatusByShelf.Values.All(status => status == "UNAVAILABLE")
                    ? "UNAVAILABLE"
                    : "PARTIAL";
        var shelfLevelIds = shelves.SelectMany(item => item.Levels).Select(item => item.Id).Distinct().ToArray();
        var codes = flattenedScans.Select(item => item.QrCode).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var books = await repository.GetBookItemsAsync(shelfLevelIds, codes, cancellationToken);
        var booksByCode = books.GroupBy(item => item.QrCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var expectedInScope = books.Where(item => item.ExpectedShelfLevelId.HasValue
                && shelfLevelIds.Contains(item.ExpectedShelfLevelId.Value))
            .GroupBy(item => item.QrCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var scanByCode = flattenedScans.GroupBy(item => item.QrCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var misplaced = scanByCode.Count(item => booksByCode.TryGetValue(item.Key, out var book)
            && book.ExpectedShelfLevelId.HasValue
            && item.Value[0].ActualShelfLevelId != book.ExpectedShelfLevelId.Value);
        var available = scanByCode.Count(item => booksByCode.TryGetValue(item.Key, out var book)
            && book.ExpectedShelfLevelId.HasValue
            && item.Value[0].ActualShelfLevelId == book.ExpectedShelfLevelId.Value);
        var shelvesWithCodes = flattenedScans.Select(scan => scan.ShelfId).ToHashSet();
        var completedLevelIds = shelves.Where(shelf => shelvesWithCodes.Contains(shelf.ShelfId))
            .SelectMany(shelf => shelf.Levels).Select(level => level.Id).ToHashSet();
        var canConcludeMissing = scopeComplete && shelves.All(shelf => shelvesWithCodes.Contains(shelf.ShelfId));
        var missingCodes = expectedInScope.Values.Where(book => canConcludeMissing && book.ExpectedShelfLevelId.HasValue
                && completedLevelIds.Contains(book.ExpectedShelfLevelId.Value) && !scanByCode.ContainsKey(book.QrCode))
            .Select(book => book.QrCode).ToArray();
        var unknownCodes = scanByCode.Keys.Where(code => !booksByCode.TryGetValue(code, out var book)
            || !book.ExpectedShelfLevelId.HasValue).ToArray();
        var totalScanned = scanByCode.Count;

        var updates = booksByCode.Values.Where(item => item.ExpectedShelfLevelId.HasValue)
            .Select(book =>
        {
            if (!scanByCode.TryGetValue(book.QrCode, out var locations)) return null;
            var actual = locations[0].ActualShelfLevelId;
            return new InventoryBookItemUpdate(book.Id, actual,
                actual == book.ExpectedShelfLevelId ? "Available" : "Misplaced");
        })
        .Where(item => item is not null)
        .Select(item => item!)
        .ToArray();

        var missingQrBooks = ReadMissingQrBooks(scans, shelves);
        var details = new
        {
            review_status = "PENDING_REVIEW",
            visual_check_status = visualCheckStatus,
            missing_qr_count = missingQrBooks.Count,
            missing_qr_books = missingQrBooks,
            shelves = shelves.Select(shelf => new
            {
                shelf_id = shelf.ShelfId,
                shelf_code = shelf.ShelfCode,
                inventory_status = scannedShelfIds.Contains(shelf.ShelfId) ? "COMPLETED" : "NOT_COMPLETED",
                visual_check_status = visualStatusByShelf[shelf.ShelfId],
                leaning_book_count = leaningObservations.Count(item => item.ShelfId == shelf.ShelfId),
                levels = shelf.Levels.Select(level => new
                {
                    shelf_level_id = level.Id,
                    level_number = level.LevelNumber,
                    scanned_qr_codes = flattenedScans.Where(scan => scan.ShelfId == shelf.ShelfId
                            && scan.ActualShelfLevelId == level.Id)
                        .Select(scan => scan.QrCode).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    tilted_qr_codes = flattenedScans.Where(scan => scan.ShelfId == shelf.ShelfId
                            && scan.ActualShelfLevelId == level.Id && scan.IsTilted)
                        .Select(scan => scan.QrCode).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                }).ToArray()
            }).ToArray(),
            misplaced_qr_codes = scanByCode.Where(item => booksByCode.TryGetValue(item.Key, out var book)
                    && book.ExpectedShelfLevelId.HasValue
                    && item.Value[0].ActualShelfLevelId != book.ExpectedShelfLevelId.Value)
                .Select(item => item.Key).ToArray(),
            missing_qr_codes = missingCodes,
            unknown_qr_codes = unknownCodes,
            tilted_qr_codes = flattenedScans.Where(scan => scan.IsTilted).Select(scan => scan.QrCode)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            leaning_book_observations = leaningObservations.Select(item => new
            {
                observation_id = item.ObservationId,
                shelf_id = item.ShelfId,
                shelf_code = item.ShelfCode,
                confidence = item.Confidence,
                tilt_degrees = item.TiltDegrees,
                observed_at_utc = item.ObservedAtUtc,
                object_key = item.ObjectKey,
                image_available = item.ImageAvailable
            }).ToArray()
        };
        var createdAt = DateTime.UtcNow;
        var reportData = JsonSerializer.Serialize(new
        {
            scopeComplete,
            totalUnknown = unknownCodes.Length,
            visualCheckStatus,
            totalLeaningBookDetections = flattenedScans.Where(scan => scan.IsTilted)
                .Select(scan => scan.QrCode).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            pendingBookUpdates = updates,
            details
        });
        var reportId = simulation
            ? InventoryWorkflowRuntimeStore.GetReport<InventoryWorkflowReportResponse>(request.JobId)?.ReportId ?? Guid.NewGuid()
            : await repository.SaveInventoryReportAsync(request.JobId,
                ReadOptionalString(payload, "scope_type", "scopeType") ?? "SHELVES",
                shelves.Count, totalScanned, available, misplaced, missingCodes.Length,
                reportData, cancellationToken);

        var tiltedCount = flattenedScans.Where(scan => scan.IsTilted).Select(scan => scan.QrCode)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var report = new InventoryWorkflowReportResponse(reportId, request.JobId,
            simulation ? "SIMULATION_INVENTORY" : "INVENTORY", request.ExecutionMode,
            shelves.Count, totalScanned, available, misplaced, missingCodes.Length, unknownCodes.Length,
            visualCheckStatus, tiltedCount,
            details, createdAt);
        if (simulation) InventoryWorkflowRuntimeStore.SetReport(request.JobId, report);
        return (report, shelves.Count);
    }

    private async Task<IReadOnlyList<string>> GetScansAsync(
        Guid jobId,
        bool simulation,
        CancellationToken cancellationToken)
    {
        var events = simulation
            ? InventoryWorkflowRuntimeStore.GetScans(jobId).Cast<string?>().ToArray()
            : await repository.GetJobEventDataAsync(jobId, ScanEventType, cancellationToken);
        return events.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item!).ToArray();
    }

    private static IReadOnlyList<FlatScan> FlattenScans(
        IReadOnlyList<string> eventData,
        IReadOnlyList<InventoryShelfScopeRecord> shelves)
    {
        var shelfById = shelves.ToDictionary(item => item.ShelfId);
        var output = new List<FlatScan>();
        foreach (var json in eventData)
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var shelfId = ReadGuid(root, "shelf_id", "shelfId");
            if (!shelfById.TryGetValue(shelfId, out var shelf)
                || !TryGet(root, "scanned_items", out var scanned)
                || scanned.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var scan in scanned.EnumerateArray())
            {
                var code = ReadOptionalString(scan, "qr_code", "qrCode")?.Trim();
                var levelNumber = ReadOptionalInt(scan, -1, "level_number", "levelNumber");
                var level = shelf.Levels.FirstOrDefault(item => item.LevelNumber == levelNumber);
                if (!string.IsNullOrWhiteSpace(code) && level is not null)
                    output.Add(new FlatScan(shelfId, code, level.Id,
                        TryGet(scan, "is_tilted", out var tilted) && tilted.ValueKind == JsonValueKind.True));
            }
        }

        return output;
    }

    private static Dictionary<Guid, string> ReadVisualChecks(
        IReadOnlyList<string?> eventData,
        string jobId,
        IReadOnlySet<Guid> shelfIds)
    {
        var output = new Dictionary<Guid, string>();
        foreach (var json in eventData.Where(item => !string.IsNullOrWhiteSpace(item)))
        {
            try
            {
                using var document = JsonDocument.Parse(json!);
                var root = document.RootElement;
                if (!string.Equals(ReadOptionalString(root, "job_id", "jobId"), jobId, StringComparison.OrdinalIgnoreCase)
                    || !TryGet(root, new[] { "shelf_id", "shelfId" }, out var shelfValue)
                    || !Guid.TryParse(shelfValue.GetString(), out var shelfId)
                    || !shelfIds.Contains(shelfId))
                    continue;
                var status = ReadOptionalString(root, "status")?.ToUpperInvariant();
                if (status is "COMPLETED" or "PARTIAL" or "UNAVAILABLE")
                    output[shelfId] = status;
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            { /* Ignore malformed historical check events. */ }
        }
        return output;
    }

    private static IReadOnlyList<TiltObservation> ReadTiltObservations(
        IReadOnlyList<string?> eventData,
        string jobId,
        IReadOnlySet<Guid> shelfIds)
    {
        var output = new List<TiltObservation>();
        var seen = new HashSet<Guid>();
        foreach (var json in eventData.Where(item => !string.IsNullOrWhiteSpace(item)))
        {
            try
            {
                using var document = JsonDocument.Parse(json!);
                var root = document.RootElement;
                if (!string.Equals(ReadOptionalString(root, "job_id", "jobId"), jobId, StringComparison.OrdinalIgnoreCase)
                    || !TryGet(root, new[] { "shelf_id", "shelfId" }, out var shelfValue)
                    || !Guid.TryParse(shelfValue.GetString(), out var shelfId)
                    || !shelfIds.Contains(shelfId)
                    || !TryGet(root, new[] { "observation_id", "observationId" }, out var observationValue)
                    || !Guid.TryParse(observationValue.GetString(), out var observationId)
                    || !seen.Add(observationId)
                    || !TryGet(root, "confidence", out var confidenceValue)
                    || !confidenceValue.TryGetDouble(out var confidence) || !double.IsFinite(confidence)
                    || !TryGet(root, new[] { "tilt_degrees", "tiltDegrees" }, out var tiltValue)
                    || !tiltValue.TryGetDouble(out var tiltDegrees) || !double.IsFinite(tiltDegrees)
                    || !TryGet(root, new[] { "observed_at_utc", "observedAtUtc" }, out var observedAtValue)
                    || !observedAtValue.TryGetDateTimeOffset(out var observedAtUtc))
                    continue;

                var shelfCode = ReadOptionalString(root, "shelf_code", "shelfCode") ?? string.Empty;
                var objectKey = ReadOptionalString(root, "object_key", "objectKey");
                var legacyImage = ReadOptionalString(root, "image_base64", "imageBase64");
                output.Add(new TiltObservation(observationId, shelfId, shelfCode, confidence, tiltDegrees, observedAtUtc,
                    objectKey, !string.IsNullOrWhiteSpace(objectKey) || !string.IsNullOrWhiteSpace(legacyImage)));
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            { /* Ignore malformed historical observation events. */ }
        }
        return output;
    }

    private async Task<CachedResponse?> FindCachedActionAsync(
        InventoryWorkflowActionRequest request,
        bool simulation,
        CancellationToken cancellationToken)
    {
        if (simulation)
        {
            return InventoryWorkflowRuntimeStore.TryGetAction(request.JobId, request.IdempotencyKey.Trim(),
                    out var cachedFingerprint, out var json)
                ? new CachedResponse(cachedFingerprint,
                    JsonSerializer.Deserialize<InventoryWorkflowActionResponse>(json, JsonOptions)!)
                : null;
        }

        var records = await repository.GetJobEventDataAsync(request.JobId, IdempotencyEventType, cancellationToken);
        foreach (var record in records.Where(item => !string.IsNullOrWhiteSpace(item)))
        {
            using var document = JsonDocument.Parse(record!);
            var root = document.RootElement;
            if (!string.Equals(ReadOptionalString(root, "key"), request.IdempotencyKey.Trim(), StringComparison.Ordinal))
                continue;
            var response = ReadRequired(root, "result");
            return new CachedResponse(ReadOptionalString(root, "fingerprint") ?? string.Empty,
                JsonSerializer.Deserialize<InventoryWorkflowActionResponse>(response.GetRawText(), JsonOptions)!);
        }

        return null;
    }

    private async Task SaveCachedActionAsync(
        InventoryWorkflowActionRequest request,
        bool simulation,
        string fingerprint,
        InventoryWorkflowActionResponse response,
        CancellationToken cancellationToken)
    {
        if (simulation)
        {
            InventoryWorkflowRuntimeStore.AddAction(request.JobId, request.IdempotencyKey.Trim(), fingerprint, response);
            return;
        }

        await repository.AppendJobStepDataAsync(request.JobId, IdempotencyEventType,
            JsonSerializer.Serialize(new
            {
                key = request.IdempotencyKey.Trim(),
                fingerprint,
                result = response
            }), cancellationToken);
    }

    private static IReadOnlyList<InventoryQrScanItem> ReadScanItems(JsonElement payload)
    {
        if (!TryGet(payload, "scanned_items", out var items) || items.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("scanned_items must be an array.");
        return JsonSerializer.Deserialize<InventoryQrScanItem[]>(items.GetRawText(), JsonOptions)
            ?? Array.Empty<InventoryQrScanItem>();
    }

    private static IReadOnlyList<VerifiedInventoryBookItem> ReadVerifiedItems(JsonElement payload)
    {
        if (!TryGet(payload, "book_items", "verified_book_items", "bookItems", out var items)
            || items.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("book_items must be an array.");
        return JsonSerializer.Deserialize<VerifiedInventoryBookItem[]>(items.GetRawText(), JsonOptions)
            ?? Array.Empty<VerifiedInventoryBookItem>();
    }

    private static Guid ReadGuid(JsonElement element, params string[] names)
    {
        var value = ReadOptionalString(element, names);
        return Guid.TryParse(value, out var result) && result != Guid.Empty
            ? result
            : throw new ArgumentException($"{names[0]} must be a valid identifier.");
    }

    private static Guid? ReadOptionalGuid(JsonElement element, params string[] names)
    {
        var value = ReadOptionalString(element, names);
        if (string.IsNullOrWhiteSpace(value)) return null;
        return Guid.TryParse(value, out var result) && result != Guid.Empty
            ? result
            : throw new ArgumentException($"{names[0]} must be a valid identifier.");
    }

    private static Guid[] ReadGuidArray(JsonElement element, params string[] names)
    {
        var value = ReadRequired(element, names);
        if (value.ValueKind != JsonValueKind.Array) throw new ArgumentException($"{names[0]} must be an array.");
        var ids = new List<Guid>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id) || id == Guid.Empty)
                throw new ArgumentException($"{names[0]} must contain valid identifiers.");
            ids.Add(id);
        }
        return ids.ToArray();
    }

    private static int ReadOptionalInt(JsonElement element, int fallback, params string[] names)
    {
        if (!TryGet(element, names, out var value) || value.ValueKind == JsonValueKind.Null) return fallback;
        return value.TryGetInt32(out var result) ? result : throw new ArgumentException($"{names[0]} must be an integer.");
    }

    private static string? ReadOptionalString(JsonElement element, params string[] names) =>
        TryGet(element, names, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonElement ReadRequired(JsonElement element, params string[] names) =>
        TryGet(element, names, out var value)
            ? value
            : throw new ArgumentException($"{names[0]} is required.");

    private static bool TryGet(JsonElement element, string name, out JsonElement value) =>
        TryGet(element, new[] { name }, out value);

    private static bool TryGet(JsonElement element, string first, string second, string third, out JsonElement value) =>
        TryGet(element, new[] { first, second, third }, out value);

    private static bool TryGet(JsonElement element, string[] names, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (names.Any(name => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static ReportReviewRecord? ReadLatestReview(IReadOnlyList<string?> events)
    {
        ReportReviewRecord? latest = null;
        foreach (var json in events)
        {
            if (string.IsNullOrWhiteSpace(json)) continue;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var status = ReadOptionalString(root, "status");
            if (string.IsNullOrWhiteSpace(status)) continue;
            var reviewedBy = ReadOptionalString(root, "reviewedBy", "reviewed_by") ?? "admin";
            var note = ReadOptionalString(root, "note");
            var reviewedAt = TryGet(root, new[] { "reviewedAtUtc", "reviewed_at_utc" }, out var dtEl)
                && dtEl.TryGetDateTimeOffset(out var dt)
                ? dt
                : DateTimeOffset.UtcNow;
            latest = new ReportReviewRecord(status, reviewedBy, reviewedAt, note);
        }
        return latest;
    }

    private static JsonElement MergeReviewIntoDetails(JsonElement details, ReportReviewRecord? review)
    {
        var dict = new Dictionary<string, object?>();
        if (details.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in details.EnumerateObject())
                dict[prop.Name] = prop.Value.Clone();
        }
        dict["review_status"] = review?.Status ?? "PENDING_REVIEW";
        if (review is not null)
        {
            dict["reviewed_by"] = review.ReviewedBy;
            dict["reviewed_at_utc"] = review.ReviewedAtUtc;
            dict["review_note"] = review.Note;
        }
        return JsonSerializer.SerializeToElement(dict, JsonOptions);
    }

    private static List<object> ReadMissingQrBooks(
        IReadOnlyList<string> eventData,
        IReadOnlyList<InventoryShelfScopeRecord> shelves)
    {
        var shelfById = shelves.ToDictionary(s => s.ShelfId);
        var list = new List<object>();
        foreach (var json in eventData)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var shelfId = ReadGuid(root, "shelf_id", "shelfId");
            if (!shelfById.TryGetValue(shelfId, out var shelf)) continue;
            if (!TryGet(root, new[] { "missing_qr_books", "missingQrBooks" }, out var arr) || arr.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var item in arr.EnumerateArray())
            {
                var levelNumber = TryGet(item, new[] { "level_number", "levelNumber" }, out var lvlEl) && lvlEl.TryGetInt32(out var lvl)
                    ? lvl : 1;
                var isTilted = TryGet(item, new[] { "is_tilted", "isTilted" }, out var tiltEl) && tiltEl.ValueKind == JsonValueKind.True;
                var tiltDeg = TryGet(item, new[] { "tilt_angle_deg", "tiltAngleDeg" }, out var degEl) && degEl.TryGetDouble(out var deg)
                    ? deg : 0.0;
                list.Add(new
                {
                    shelf_id = shelf.ShelfId,
                    shelf_code = shelf.ShelfCode,
                    level_number = levelNumber,
                    is_tilted = isTilted,
                    tilt_angle_deg = tiltDeg
                });
            }
        }
        return list;
    }

    private sealed record ReportReviewRecord(string Status, string ReviewedBy, DateTimeOffset ReviewedAtUtc, string? Note);
    private sealed record CachedResponse(string Fingerprint, InventoryWorkflowActionResponse Response);
    private sealed record FlatScan(Guid ShelfId, string QrCode, Guid ActualShelfLevelId, bool IsTilted);
    private sealed record TiltObservation(
        Guid ObservationId,
        Guid ShelfId,
        string ShelfCode,
        double Confidence,
        double TiltDegrees,
        DateTimeOffset ObservedAtUtc,
        string? ObjectKey,
        bool ImageAvailable);
}
