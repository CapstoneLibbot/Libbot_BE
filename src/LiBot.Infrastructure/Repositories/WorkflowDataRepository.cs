using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class WorkflowDataRepository(LiBotDbContext db) : IWorkflowDataRepository
{
    public async Task<SimulationEndpointRecord?> GetSimulationEndpointAsync(CancellationToken cancellationToken)
    {
        var endpoint = await db.Endpoints.AsNoTracking().FirstOrDefaultAsync(item =>
            item.IsActive && EF.Functions.Like(item.Name, "%A3%"), cancellationToken);
        return endpoint is null ? null : new SimulationEndpointRecord(endpoint.Id, endpoint.Name, endpoint.MapId,
            endpoint.PositionX, endpoint.PositionY, endpoint.Theta);
    }

    public async Task<SimulationMapRecord?> GetMapAsync(Guid mapId, CancellationToken cancellationToken)
    {
        var map = await db.Maps.AsNoTracking().FirstOrDefaultAsync(item => item.Id == mapId, cancellationToken);
        return map is null ? null : new SimulationMapRecord(map.Id, map.Name, map.Width, map.Height);
    }

    public async Task<WorkflowJobRecord?> GetJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
        return job is null ? null : new WorkflowJobRecord(job.ExecutionMode, job.StartedAtUtc);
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
}
