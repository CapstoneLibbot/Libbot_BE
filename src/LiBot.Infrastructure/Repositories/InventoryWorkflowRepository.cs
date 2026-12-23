using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Library;
using LiBot.Domain.Job;
using LiBot.Domain.Inventory;
using System.Text.Json;
using System.Text.Json.Nodes;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class InventoryWorkflowRepository(LiBotDbContext db) : IInventoryWorkflowRepository
{
    public async Task InitializeReportAsync(Guid jobId, JsonElement shelves, CancellationToken cancellationToken)
    {
        if (shelves.ValueKind != JsonValueKind.Array || shelves.GetArrayLength() == 0)
            throw new ArgumentException("Inventory scope must contain shelves.");
        var shelfIds = shelves.EnumerateArray().Select(item =>
        {
            var value = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("shelf_id", out var id)
                ? id.ToString() : item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            return Guid.TryParse(value, out var parsed) ? parsed : Guid.Empty;
        }).ToArray();
        if (shelfIds.Any(id => id == Guid.Empty) || shelfIds.Distinct().Count() != shelfIds.Length)
            throw new ArgumentException("Inventory scope contains invalid shelf IDs.");
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken)
            : null;
        var job = await db.Jobs.SingleAsync(item => item.Id == jobId, cancellationToken);
        var report = await db.InventoryReports.SingleOrDefaultAsync(item => item.JobId == jobId, cancellationToken);
        var levels = await db.ShelfLevels.AsNoTracking().Where(level => shelfIds.Contains(level.ShelfId))
            .Select(level => level.Id).ToArrayAsync(cancellationToken);
        var books = await db.BookItems.AsNoTracking()
            .Where(item => item.ExpectedShelfLevelId.HasValue && levels.Contains(item.ExpectedShelfLevelId.Value))
            .Select(item => new { item.Id, item.Barcode, item.ExpectedShelfLevelId })
            .ToListAsync(cancellationToken);
        var data = JsonSerializer.Serialize(new { scopeComplete = false, details = new { shelves = shelfIds.Select(id =>
            new { shelf_id = id, inventory_status = "NOT_COMPLETED" }).ToArray() } });
        if (report is null)
        {
            report = new InventoryReport(job.Id, job.ScopeContext, shelfIds.Length, 0, 0, 0, 0, data);
            db.InventoryReports.Add(report);
        }
        var existingBookIds = (await db.InventoryReportDetails.Where(item => item.ReportId == report.Id && item.BookItemId.HasValue)
            .Select(item => item.BookItemId!.Value).ToListAsync(cancellationToken)).ToHashSet();
        foreach (var book in books)
            if (!existingBookIds.Contains(book.Id))
                db.InventoryReportDetails.Add(new InventoryReportDetail(report.Id, book.Id, book.Barcode,
                    book.ExpectedShelfLevelId, null, InventoryReportDetailStatus.Process, null));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task FinalizeDetailStatusesAsync(Guid jobId, bool succeeded, CancellationToken cancellationToken)
    {
        var reportId = await db.InventoryReports.Where(report => report.JobId == jobId)
            .Select(report => report.Id).SingleAsync(cancellationToken);
        var pending = await db.InventoryReportDetails.Where(detail => detail.ReportId == reportId
            && detail.Status == InventoryReportDetailStatus.Process).ToListAsync(cancellationToken);
        foreach (var detail in pending)
        {
            InventoryReportDetailResult? result = succeeded ? InventoryReportDetailResult.Missing : null;
            detail.UpdateObservation(null, succeeded ? InventoryReportDetailStatus.Complete : InventoryReportDetailStatus.Fail, result);
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<InventoryShelfScopeRecord>> ResolveScopeAsync(
        Guid floorId,
        Guid? mapId,
        IReadOnlyCollection<Guid> targetShelfIds,
        CancellationToken cancellationToken)
    {
        var requestedIds = targetShelfIds.Distinct().ToArray();
        if ((floorId == Guid.Empty && (!mapId.HasValue || mapId.Value == Guid.Empty))
            || requestedIds.Length == 0
            || requestedIds.Any(id => id == Guid.Empty))
            throw new ArgumentException("A floor or map and at least one valid shelf are required.");

        var shelves = await (from shelf in db.Shelves.AsNoTracking()
                             join aisle in db.Aisles.AsNoTracking() on shelf.AisleId equals aisle.Id
                             join anchor in db.ShelfAnchors.AsNoTracking() on shelf.Id equals anchor.ShelfId
                             join endpoint in db.Endpoints.AsNoTracking() on anchor.StartEndpointId equals endpoint.Id
                             join endEndpoint in db.Endpoints.AsNoTracking() on anchor.EndEndpointId equals endEndpoint.Id
                             join map in db.Maps.AsNoTracking() on anchor.MapId equals map.Id
                             where requestedIds.Contains(shelf.Id)
                                 && (floorId == Guid.Empty || aisle.FloorId == floorId)
                                 && aisle.Status == AisleStatus.Active
                                 && shelf.Status == ShelfStatus.Active
                                 && endpoint.IsActive
                                 && endEndpoint.IsActive
                                 && endEndpoint.MapId == anchor.MapId
                                 && endpoint.MapId == anchor.MapId
                                 && (!mapId.HasValue || anchor.MapId == mapId.Value)
                             orderby aisle.Name, shelf.Name
                             select new { Shelf = shelf, Aisle = aisle, Endpoint = endpoint, EndEndpoint = endEndpoint, Map = map })
            .ToListAsync(cancellationToken);

        if (shelves.Count != requestedIds.Length)
            throw new InvalidOperationException("Every selected shelf must belong to the chosen floor and have an active navigation endpoint on the selected map.");

        var shelfIds = shelves.Select(item => item.Shelf.Id).ToArray();
        var levels = await db.ShelfLevels.AsNoTracking()
            .Where(item => shelfIds.Contains(item.ShelfId) && item.Status == ShelfStatus.Active)
            .OrderBy(item => item.LevelNumber)
            .Select(item => new { item.Id, item.ShelfId, item.LevelNumber })
            .ToListAsync(cancellationToken);

        var requestedOrder = requestedIds.Select((id, index) => (id, index)).ToDictionary(item => item.id, item => item.index);
        return shelves.OrderBy(item => requestedOrder[item.Shelf.Id]).Select(item => CreateScopeRecord(
            item.Shelf.Id,
            item.Shelf.Name,
            item.Shelf.Name,
            item.Endpoint,
            item.EndEndpoint,
            levels.Where(level => level.ShelfId == item.Shelf.Id)
                .Select(level => new InventoryShelfLevelRecord(level.Id, level.LevelNumber))
                .ToArray())).ToArray();
    }

    public async Task<InventoryShelfScopeRecord?> GetShelfScopeAsync(Guid shelfId, CancellationToken cancellationToken)
    {
        var item = await (from shelf in db.Shelves.AsNoTracking()
                          join anchor in db.ShelfAnchors.AsNoTracking() on shelf.Id equals anchor.ShelfId
                          join endpoint in db.Endpoints.AsNoTracking() on anchor.StartEndpointId equals endpoint.Id
                          join endEndpoint in db.Endpoints.AsNoTracking() on anchor.EndEndpointId equals endEndpoint.Id
                          where shelf.Id == shelfId
                              && shelf.Status == ShelfStatus.Active
                              && endpoint.IsActive
                              && endEndpoint.IsActive
                              && endEndpoint.MapId == anchor.MapId
                              && endpoint.MapId == anchor.MapId
                          select new
                          {
                              shelf.Id,
                              Code = shelf.Name,
                              shelf.Name,
                              Endpoint = endpoint,
                              EndEndpoint = endEndpoint
                          }).FirstOrDefaultAsync(cancellationToken);
        if (item is null) return null;

        var levels = await db.ShelfLevels.AsNoTracking()
            .Where(level => level.ShelfId == shelfId && level.Status == ShelfStatus.Active)
            .OrderBy(level => level.LevelNumber)
            .Select(level => new InventoryShelfLevelRecord(level.Id, level.LevelNumber))
            .ToListAsync(cancellationToken);
        return CreateScopeRecord(item.Id, item.Code, item.Name, item.Endpoint, item.EndEndpoint, levels);
    }

    public async Task<bool> IsShelfInJobScopeAsync(Guid jobId, Guid shelfId, CancellationToken cancellationToken)
    {
        var scope = await db.Jobs.AsNoTracking().Where(job => job.Id == jobId)
            .Select(job => job.ScopeContext).SingleOrDefaultAsync(cancellationToken);
        if (scope is null) return false;
        using var document = JsonDocument.Parse(scope);
        var root = document.RootElement;
        if (!root.TryGetProperty("target_shelves", out var shelves) || shelves.ValueKind != JsonValueKind.Array)
            return false;
        return shelves.EnumerateArray().Any(value => Guid.TryParse(value.ToString(), out var id) && id == shelfId);
    }

    public async Task<IReadOnlyList<InventoryShelfScopeRecord>?> GetJobShelfSnapshotAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var configurations = await db.JobSteps.AsNoTracking().Where(step => step.JobId == jobId)
            .Select(step => step.Configuration).ToListAsync(cancellationToken);
        foreach (var configuration in configurations)
        {
            using var document = JsonDocument.Parse(configuration);
            var root = document.RootElement;
            if (!root.TryGetProperty("output_mapping", out var mapping) || mapping.ValueKind != JsonValueKind.Object
                || !mapping.TryGetProperty("data.selected_shelf", out _)) continue;
            var shelves = root.GetProperty("params").GetProperty("payload").GetProperty("shelves");
            return JsonSerializer.Deserialize<InventoryShelfScopeRecord[]>(shelves.GetRawText());
        }
        return null;
    }

    public async Task<IReadOnlyList<InventoryBookItemRecord>> GetBookItemsAsync(
        IReadOnlyCollection<Guid> shelfLevelIds,
        IReadOnlyCollection<string> qrCodes,
        CancellationToken cancellationToken)
    {
        var levels = shelfLevelIds.Distinct().ToArray();
        var codes = qrCodes.Where(code => !string.IsNullOrWhiteSpace(code)).Select(code => code.Trim()).Distinct().ToArray();
        if (levels.Length == 0 && codes.Length == 0) return Array.Empty<InventoryBookItemRecord>();

        return await db.BookItems.AsNoTracking()
            .Where(item => (item.ExpectedShelfLevelId.HasValue && levels.Contains(item.ExpectedShelfLevelId.Value))
                || codes.Contains(item.Barcode))
            .Select(item => new InventoryBookItemRecord(
                item.Id,
                item.Barcode,
                item.ExpectedShelfLevelId,
                item.CurrentShelfLevelId,
                item.Status.ToString()))
            .ToListAsync(cancellationToken);
    }

    public async Task<int> UpdateBookItemsAsync(
        IReadOnlyCollection<InventoryBookItemUpdate> updates,
        CancellationToken cancellationToken)
    {
        var affected = await StageBookItemsAsync(updates, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return affected;
    }

    private async Task<int> StageBookItemsAsync(IReadOnlyCollection<InventoryBookItemUpdate> updates,
        CancellationToken cancellationToken)
    {
        var byId = updates.Where(item => item.BookItemId != Guid.Empty)
            .GroupBy(item => item.BookItemId)
            .Select(group => group.Last())
            .ToDictionary(item => item.BookItemId);
        if (byId.Count == 0) return 0;

        var ids = byId.Keys.ToArray();
        var items = await db.BookItems.Where(item => ids.Contains(item.Id)).ToListAsync(cancellationToken);
        foreach (var item in items)
        {
            var update = byId[item.Id];
            item.ApplyInventoryResult(update.ShelfLevelId, update.Status);
        }

        return items.Count;
    }

    public async Task<Guid> AppendJobStepDataAsync(
        Guid jobId,
        string eventType,
        string? data,
        CancellationToken cancellationToken)
    {
        var id = await JobEventPersistence.AppendJobStepDataAsync(db, jobId, eventType, data, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return id;
    }

    public async Task<Guid> SaveShelfScanAsync(Guid jobId, string data,
        IReadOnlyList<VerifiedInventoryBookItem> verified, IReadOnlyList<InventoryQrScanItem> scans,
        CancellationToken cancellationToken)
    {
        var eventId = await StageShelfScanAsync(jobId, data, verified, scans, false, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return eventId;
    }

    public async Task<int> SaveShelfScanAndUpdateAsync(Guid jobId, string data,
        IReadOnlyList<VerifiedInventoryBookItem> verified, IReadOnlyList<InventoryQrScanItem> scans,
        IReadOnlyCollection<InventoryBookItemUpdate> updates, CancellationToken cancellationToken)
    {
        using var current = JsonDocument.Parse(data);
        var key = current.RootElement.GetProperty("idempotency_key").GetString();
        var fingerprint = current.RootElement.GetProperty("request_fingerprint").GetString();
        var existingEvents = await JobEventPersistence.GetEventDataAsync(db, jobId, "INVENTORY_SCAN", cancellationToken);
        foreach (var raw in existingEvents.Where(value => !string.IsNullOrWhiteSpace(value)))
        {
            using var existing = JsonDocument.Parse(raw!);
            if (!existing.RootElement.TryGetProperty("idempotency_key", out var existingKey)
                || existingKey.ValueKind != JsonValueKind.String || existingKey.GetString() != key) continue;
            if (!existing.RootElement.TryGetProperty("request_fingerprint", out var existingFingerprint)
                || existingFingerprint.GetString() != fingerprint)
                throw new InvalidOperationException("idempotencyKey was already used with a different action or payload.");
            return existing.RootElement.TryGetProperty("affected_records", out var previousAffected)
                && previousAffected.TryGetInt32(out var count) ? count : 0;
        }
        var affected = await StageBookItemsAsync(updates, cancellationToken);
        var scanData = JsonNode.Parse(data)!.AsObject();
        scanData["affected_records"] = affected;
        await StageShelfScanAsync(jobId, scanData.ToJsonString(), verified, scans, true, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return affected;
    }

    private async Task<Guid> StageShelfScanAsync(Guid jobId, string data,
        IReadOnlyList<VerifiedInventoryBookItem> verified, IReadOnlyList<InventoryQrScanItem> scans,
        bool requireReport, CancellationToken cancellationToken)
    {
        var reports = db.InventoryReports.Where(item => item.JobId == jobId);
        var report = requireReport
            ? await reports.SingleOrDefaultAsync(cancellationToken)
            : await reports.OrderByDescending(item => item.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken);
        if (requireReport && report is null)
            throw new InvalidOperationException("The inventory report has not been initialized for this job.");
        var eventId = await JobEventPersistence.AppendJobStepDataAsync(db, jobId, "INVENTORY_SCAN", data, cancellationToken);
        if (report is not null)
        {
            var existing = await db.InventoryReportDetails.Where(item => item.ReportId == report.Id).ToListAsync(cancellationToken);
            foreach (var item in verified)
            {
                InventoryReportDetailResult? result = item.Status.ToUpperInvariant() switch
                {
                    "AVAILABLE" => InventoryReportDetailResult.Available,
                    "MISPLACED" => InventoryReportDetailResult.Misplaced,
                    "MISSING" => InventoryReportDetailResult.Missing,
                    _ => null
                };
                var detail = existing.FirstOrDefault(row => string.Equals(row.QrCode, item.QrCode, StringComparison.OrdinalIgnoreCase));
                if (detail is null)
                {
                    detail = new InventoryReportDetail(report.Id, item.BookItemId, item.QrCode,
                        item.ExpectedShelfLevelId, item.ActualShelfLevelId, InventoryReportDetailStatus.Complete, result,
                        isTilted: item.IsTilted);
                    existing.Add(detail);
                    db.InventoryReportDetails.Add(detail);
                }
                else detail.UpdateObservation(item.ActualShelfLevelId, InventoryReportDetailStatus.Complete, result,
                    isTilted: item.IsTilted);
            }
        }
        return eventId;
    }

    public async Task<int> ReviewReportItemsAsync(
        Guid jobId,
        InventoryReportReviewItemsRequest request,
        CancellationToken cancellationToken)
    {
        var report = await db.InventoryReports.SingleOrDefaultAsync(r => r.JobId == jobId, cancellationToken)
            ?? throw new KeyNotFoundException("The inventory report for this job was not found.");

        var detailsQuery = db.InventoryReportDetails.Where(d => d.ReportId == report.Id);
        if (request.DetailIds is { Length: > 0 })
        {
            var idSet = request.DetailIds.Where(id => id != Guid.Empty).ToHashSet();
            detailsQuery = detailsQuery.Where(d => idSet.Contains(d.Id));
        }
        else if (request.ShelfLevelId is Guid levelId && levelId != Guid.Empty)
        {
            detailsQuery = detailsQuery.Where(d => d.ExpectedShelfLevelId == levelId || d.DetectedShelfLevelId == levelId);
        }
        else if (request.ShelfId is Guid shelfId && shelfId != Guid.Empty)
        {
            var levelIds = await db.ShelfLevels.AsNoTracking()
                .Where(l => l.ShelfId == shelfId)
                .Select(l => l.Id)
                .ToListAsync(cancellationToken);
            detailsQuery = detailsQuery.Where(d =>
                (d.ExpectedShelfLevelId.HasValue && levelIds.Contains(d.ExpectedShelfLevelId.Value))
                || (d.DetectedShelfLevelId.HasValue && levelIds.Contains(d.DetectedShelfLevelId.Value)));
        }

        var details = await detailsQuery.ToListAsync(cancellationToken);
        if (details.Count == 0)
            return 0;

        var targetReviewStatus = request.Approve
            ? InventoryReportDetailReviewStatus.Approved
            : InventoryReportDetailReviewStatus.Rejected;

        var updates = new List<InventoryBookItemUpdate>();
        foreach (var detail in details)
        {
            detail.SetReviewStatus(targetReviewStatus);
            if (!request.Approve || !detail.BookItemId.HasValue)
                continue;

            var statusStr = detail.Result switch
            {
                InventoryReportDetailResult.Misplaced => "Misplaced",
                InventoryReportDetailResult.Missing => "Missing",
                _ => "Available"
            };
            var targetLevelId = detail.Result == InventoryReportDetailResult.Missing
                ? detail.ExpectedShelfLevelId
                : detail.DetectedShelfLevelId ?? detail.ExpectedShelfLevelId;
            updates.Add(new InventoryBookItemUpdate(detail.BookItemId.Value, targetLevelId, statusStr));
        }

        if (updates.Count > 0)
            await StageBookItemsAsync(updates, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        return details.Count;
    }

    public async Task<IReadOnlyList<string?>> GetJobEventDataAsync(
        Guid jobId,
        string eventType,
        CancellationToken cancellationToken) =>
        await JobEventPersistence.GetEventDataAsync(db, jobId, eventType, cancellationToken);

    public async Task<Guid> SaveInventoryReportAsync(
        Guid jobId,
        string scopeType,
        int totalShelves,
        int totalBooksScanned,
        int totalAvailable,
        int totalMisplaced,
        int totalMissing,
        string data,
        CancellationToken cancellationToken)
    {
        var job = await db.Jobs.AsNoTracking().SingleAsync(item => item.Id == jobId, cancellationToken);
        var report = await db.InventoryReports.FirstOrDefaultAsync(item => item.JobId == jobId, cancellationToken);
        if (report is null)
        {
            report = new InventoryReport(jobId, job.ScopeContext, totalShelves,
                totalBooksScanned, totalAvailable, totalMisplaced, totalMissing, data);
            await db.InventoryReports.AddAsync(report, cancellationToken);
        }
        else
            report.UpdateSummary(totalShelves, totalBooksScanned, totalAvailable, totalMisplaced, totalMissing, data);
        report.UpdateJobStatus(job.Status);
        await db.SaveChangesAsync(cancellationToken);
        await InventoryReportDetailMaterializer.EnsureAsync(db, report, cancellationToken);
        return report.Id;
    }

    public async Task<InventoryReportRecord?> GetInventoryReportAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var report = await db.InventoryReports.AsNoTracking()
            .Where(item => item.JobId == jobId)
            .OrderByDescending(item => item.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        return report is null
            ? null
            : new InventoryReportRecord(report.Id, jobId, report.ScopeContext, report.TotalShelves,
                report.TotalBooksScanned, report.TotalAvailable, report.TotalMisplaced, report.TotalMissing,
                report.Data ?? "{}", report.CreatedAtUtc, report.Status.ToString());
    }

    private static InventoryShelfScopeRecord CreateScopeRecord(
        Guid shelfId,
        string code,
        string name,
        Endpoint startEndpoint,
        Endpoint endEndpoint,
        IReadOnlyList<InventoryShelfLevelRecord> levels)
    {
        if (levels.Count != 2 || !levels.Any(item => item.LevelNumber == 1) || !levels.Any(item => item.LevelNumber == 2))
            throw new InvalidOperationException($"Shelf '{code}' must have exactly level 1 and level 2 configured for the two-tier scanner.");

        var start = new InventoryNavigationTargetRecord(startEndpoint.Id, startEndpoint.Name,
            startEndpoint.PositionX, startEndpoint.PositionY, startEndpoint.Theta, startEndpoint.MapId);
        var end = new InventoryNavigationTargetRecord(endEndpoint.Id, endEndpoint.Name,
            endEndpoint.PositionX, endEndpoint.PositionY, endEndpoint.Theta, endEndpoint.MapId);
        InventoryEndpointValidator.Validate(start, end);
        return new InventoryShelfScopeRecord(shelfId, code, name, start,
            levels.OrderBy(item => item.LevelNumber).ToArray(), start, end);
    }
}
