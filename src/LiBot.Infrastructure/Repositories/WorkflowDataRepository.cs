using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class WorkflowDataRepository(LiBotDbContext db) : IWorkflowDataRepository
{
    public async Task<WorkflowJobRecord?> GetJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
        return job is null ? null : new WorkflowJobRecord(job.StartedAtUtc);
    }

    public async Task<PatrolMapRecord?> GetPatrolMapAsync(Guid mapId, CancellationToken cancellationToken)
    {
        var map = await db.Maps.AsNoTracking().FirstOrDefaultAsync(item => item.Id == mapId, cancellationToken);
        return map is null ? null : new PatrolMapRecord(map.Id, map.FloorId, map.Status.ToString());
    }

    public async Task<IReadOnlyList<PatrolEndpointRecord>> GetPatrolEndpointsAsync(
        IReadOnlyCollection<Guid> endpointIds, CancellationToken cancellationToken)
    {
        if (endpointIds.Count == 0) return Array.Empty<PatrolEndpointRecord>();
        return await db.Endpoints.AsNoTracking()
            .Where(item => endpointIds.Contains(item.Id))
            .Select(item => new PatrolEndpointRecord(item.Id, item.MapId, item.Name,
                item.PositionX, item.PositionY, item.Theta, item.IsActive))
            .ToListAsync(cancellationToken);
    }

    public async Task<Guid?> ResolveShelfLevelAsync(string? shelfCode, int? levelNumber, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(shelfCode)) return null;
        return await (from level in db.ShelfLevels.AsNoTracking()
                      join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id
                      where shelf.Name == shelfCode
                          && (!levelNumber.HasValue || level.LevelNumber == levelNumber.Value)
                      orderby level.LevelNumber
                      select (Guid?)level.Id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<InventoryBookRecord?> GetInventoryBookAsync(string barcode, CancellationToken cancellationToken)
    {
        var item = await db.BookItems.AsNoTracking()
            .FirstOrDefaultAsync(bookItem => bookItem.Barcode == barcode, cancellationToken);
        if (item is null) return null;
        var expectedShelfCode = item.ExpectedShelfLevelId is Guid levelId
            ? await (from level in db.ShelfLevels.AsNoTracking()
                     join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id
                     where level.Id == levelId
                     select shelf.Name).FirstOrDefaultAsync(cancellationToken)
            : null;
        return new InventoryBookRecord(item.ExpectedShelfLevelId, expectedShelfCode);
    }

    public async Task RecordInventoryAsync(string barcode, Guid? shelfLevelId, CancellationToken cancellationToken)
    {
        var item = await db.BookItems.FirstOrDefaultAsync(bookItem => bookItem.Barcode == barcode, cancellationToken);
        if (item is null) return;
        item.RecordInventory(shelfLevelId);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<Guid> AppendJobStepDataAsync(Guid jobId, string eventType, string? data, CancellationToken cancellationToken)
    {
        var id = await JobEventPersistence.AppendJobStepDataAsync(db, jobId, eventType, data, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return id;
    }

    public async Task<IReadOnlyList<string?>> GetJobEventDataAsync(
        Guid jobId, string eventType, CancellationToken cancellationToken) =>
        await JobEventPersistence.GetEventDataAsync(db, jobId, eventType, cancellationToken);

    public Task<int> CountMissingBooksAsync(IReadOnlyCollection<Guid> shelfLevelIds,
        IReadOnlyCollection<string> scannedBarcodes, CancellationToken cancellationToken)
    {
        var levels = shelfLevelIds.ToArray();
        var barcodes = scannedBarcodes.ToArray();
        return db.BookItems.CountAsync(item => item.ExpectedShelfLevelId.HasValue
            && levels.Contains(item.ExpectedShelfLevelId.Value)
            && !barcodes.Contains(item.Barcode), cancellationToken);
    }

    public async Task<Guid> SaveInventoryReportAsync(Guid jobId, string scopeType,
        int totalBooksScanned, int correctlyPlaced, int misplaced, int missing, string data,
        CancellationToken cancellationToken)
    {
        var job = await db.Jobs.AsNoTracking().SingleAsync(item => item.Id == jobId, cancellationToken);
        var report = new InventoryReport(jobId, job.ScopeContext, 1,
            totalBooksScanned, correctlyPlaced, misplaced, missing, data);
        report.UpdateJobStatus(job.Status);
        await db.InventoryReports.AddAsync(report, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await InventoryReportDetailMaterializer.EnsureAsync(db, report, cancellationToken);
        return report.Id;
    }

    public async Task<Guid> SavePatrolReportAsync(Guid jobId, PatrolReportWriteData reportData,
        CancellationToken cancellationToken)
    {
        // A patrol report is opened before dispatch and updated as each endpoint image arrives.
        var report = await db.PatrolReports
            .OrderByDescending(item => item.CreatedAtUtc)
            .FirstOrDefaultAsync(item => item.JobId == jobId, cancellationToken);
        if (report is not null && reportData.OnlyWhileProcessing)
        {
            await db.PatrolReports
                .Where(item => item.Id == report.Id && item.Status == PatrolReportStatus.Process)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Data, reportData.Data.Trim()),
                    cancellationToken);
            return report.Id;
        }

        if (report is null)
        {
            report = new PatrolReport(jobId, reportData.Status, reportData.Data);
            await db.PatrolReports.AddAsync(report, cancellationToken);
        }
        else
        {
            report.Update(reportData.Status, reportData.Data);
        }
        await db.SaveChangesAsync(cancellationToken);
        return report.Id;
    }

    public async Task InitializePatrolReportAsync(
        Guid jobId,
        string jobName,
        IReadOnlyList<LiBot.Application.Workflow.PatrolPointPlanInput> points,
        CancellationToken cancellationToken)
    {
        var report = await db.PatrolReports.FirstOrDefaultAsync(r => r.JobId == jobId, cancellationToken);
        if (report is null)
        {
            report = new PatrolReport(jobId, PatrolReportStatus.Process, null, jobName, points.Count, 0, 0);
            await db.PatrolReports.AddAsync(report, cancellationToken);
        }
        else
        {
            report.UpdateSummary(jobName, points.Count, 0, 0, PatrolReportStatus.Process);
        }

        var existingItems = await db.PatrolReportItems.Where(x => x.ReportId == report.Id).ToListAsync(cancellationToken);
        if (existingItems.Count == 0)
        {
            for (var i = 0; i < points.Count; i++)
            {
                var p = points[i];
                await db.PatrolReportItems.AddAsync(
                    new PatrolReportItem(report.Id, i + 1, p.EndpointId, p.EndpointName),
                    cancellationToken);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RecordPatrolItemCapturedAsync(
        Guid jobId,
        int? sequence,
        Guid? endpointId,
        string? endpointName,
        string objectKey,
        DateTime capturedAtUtc,
        CancellationToken cancellationToken)
    {
        var (report, items) = await EnsurePatrolReportLoadedAsync(jobId, cancellationToken);
        var item = FindPatrolItem(items, sequence, endpointId);
        if (item is null && endpointId is Guid epId && epId != Guid.Empty)
        {
            var nextSeq = sequence ?? (items.Count + 1);
            item = new PatrolReportItem(report.Id, nextSeq, epId, endpointName ?? "Point");
            await db.PatrolReportItems.AddAsync(item, cancellationToken);
            items.Add(item);
        }

        if (item is not null)
            item.MarkCaptured(objectKey, capturedAtUtc);

        RecalculatePatrolSummary(report, items);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RecordPatrolItemFailureAsync(
        Guid jobId,
        int? sequence,
        Guid? endpointId,
        string reason,
        CancellationToken cancellationToken)
    {
        var (report, items) = await EnsurePatrolReportLoadedAsync(jobId, cancellationToken);
        var item = FindPatrolItem(items, sequence, endpointId);
        if (item is not null)
            item.MarkFailed(reason);

        RecalculatePatrolSummary(report, items);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<PatrolReportDetailDto?> GetPatrolReportDetailAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var report = await db.PatrolReports.AsNoTracking()
            .OrderByDescending(r => r.CreatedAtUtc)
            .FirstOrDefaultAsync(r => r.JobId == jobId, cancellationToken);
        if (report is null) return null;

        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
        var robotName = job is null
            ? null
            : await db.Robots.AsNoTracking().Where(r => r.Id == job.RobotId).Select(r => r.Name).FirstOrDefaultAsync(cancellationToken);
        var mapName = job?.MapId is Guid mapId
            ? await db.Maps.AsNoTracking().Where(m => m.Id == mapId).Select(m => m.Name).FirstOrDefaultAsync(cancellationToken)
            : null;

        var items = await db.PatrolReportItems.AsNoTracking()
            .Where(i => i.ReportId == report.Id)
            .OrderBy(i => i.Sequence)
            .Select(i => new PatrolReportItemDto(
                i.Id,
                i.Sequence,
                i.EndpointId,
                i.EndpointName,
                i.Status.ToString().ToUpperInvariant(),
                i.FailureReason,
                i.ObjectKey,
                null,
                i.CapturedAtUtc))
            .ToListAsync(cancellationToken);

        double? durationSec = job?.StartedAtUtc is DateTime start && job?.CompletedAtUtc is DateTime end
            ? Math.Max(0, (end - start).TotalSeconds)
            : null;

        var statusStr = report.Status switch
        {
            PatrolReportStatus.Complete => "COMPLETED",
            PatrolReportStatus.PartiallyCompleted => "PARTIAL",
            PatrolReportStatus.Fail => "FAILED",
            _ => "IN_PROGRESS"
        };

        return new PatrolReportDetailDto(
            report.Id,
            report.JobId,
            string.IsNullOrWhiteSpace(report.JobName) ? (job?.Name ?? "Tuần tra") : report.JobName,
            job?.RobotId ?? Guid.Empty,
            robotName,
            job?.MapId,
            mapName,
            statusStr,
            report.TotalEndpoints > 0 ? report.TotalEndpoints : items.Count,
            report.CapturedCount,
            report.FailedCount,
            job?.StartedAtUtc,
            job?.CompletedAtUtc,
            durationSec,
            items);
    }

    private async Task<(PatrolReport Report, List<PatrolReportItem> Items)> EnsurePatrolReportLoadedAsync(
        Guid jobId, CancellationToken cancellationToken)
    {
        var report = await db.PatrolReports
            .OrderByDescending(r => r.CreatedAtUtc)
            .FirstOrDefaultAsync(r => r.JobId == jobId, cancellationToken);
        if (report is null)
        {
            var jobName = await db.Jobs.AsNoTracking()
                .Where(j => j.Id == jobId)
                .Select(j => j.Name)
                .FirstOrDefaultAsync(cancellationToken);
            report = new PatrolReport(jobId, PatrolReportStatus.Process, null, jobName);
            await db.PatrolReports.AddAsync(report, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }

        var items = await db.PatrolReportItems
            .Where(i => i.ReportId == report.Id)
            .OrderBy(i => i.Sequence)
            .ToListAsync(cancellationToken);
        return (report, items);
    }

    private static PatrolReportItem? FindPatrolItem(List<PatrolReportItem> items, int? sequence, Guid? endpointId)
    {
        if (sequence.HasValue)
        {
            var bySeq = items.FirstOrDefault(i => i.Sequence == sequence.Value);
            if (bySeq is not null) return bySeq;
        }
        return endpointId.HasValue
            ? items.FirstOrDefault(i => i.EndpointId == endpointId.Value && i.Status == PatrolReportItemStatus.Pending)
              ?? items.FirstOrDefault(i => i.EndpointId == endpointId.Value)
            : null;
    }

    private static void RecalculatePatrolSummary(PatrolReport report, List<PatrolReportItem> items)
    {
        var total = Math.Max(report.TotalEndpoints, items.Count);
        var captured = items.Count(i => i.Status == PatrolReportItemStatus.Captured);
        var failed = items.Count(i => i.Status == PatrolReportItemStatus.Failed);
        var pending = items.Count(i => i.Status == PatrolReportItemStatus.Pending);

        var status = pending > 0
            ? PatrolReportStatus.Process
            : captured == total && total > 0
                ? PatrolReportStatus.Complete
                : captured > 0
                    ? PatrolReportStatus.PartiallyCompleted
                    : PatrolReportStatus.Fail;

        report.UpdateSummary(report.JobName, total, captured, failed, status);
    }
}
