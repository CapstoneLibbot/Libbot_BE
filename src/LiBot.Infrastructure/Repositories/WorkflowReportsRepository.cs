using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class WorkflowReportsRepository(LiBotDbContext db) : IWorkflowReportsRepository
{
    public async Task<ReportPage<InventoryReportListItem>> GetInventoryReportsAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken,
        Guid? robotId = null,
        Guid? mapId = null,
        Guid? floorId = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null)
    {
        var source = db.InventoryReports.AsNoTracking();
        if (fromUtc.HasValue)
            source = source.Where(item => item.CreatedAtUtc >= fromUtc.Value);
        if (toUtc.HasValue)
            source = source.Where(item => item.CreatedAtUtc <= toUtc.Value);

        if (robotId.HasValue || mapId.HasValue || floorId.HasValue)
        {
            var jobIds = BuildFilteredJobIds(robotId, mapId, floorId);
            source = source.Where(item => jobIds.Contains(item.JobId));
        }

        var total = await source.CountAsync(cancellationToken);
        var reports = await source.OrderByDescending(item => item.CreatedAtUtc)
            .ThenByDescending(item => item.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var jobNames = await GetJobNamesAsync(reports.Select(item => item.JobId), cancellationToken);
        var items = reports.Select(report => new InventoryReportListItem(
            report.Id,
            report.JobId,
            jobNames.GetValueOrDefault(report.JobId),
            ReadScopeType(report.ScopeContext),
            report.TotalShelves,
            report.TotalBooksScanned,
            report.TotalAvailable,
            report.TotalMisplaced,
            report.TotalMissing,
            report.CreatedAtUtc,
            report.ScopeContext,
            report.TotalTilted,
            (int)report.Status)).ToArray();
        return new ReportPage<InventoryReportListItem>(items, total, page, pageSize);
    }

    public async Task<InventoryReportDetailResponse?> GetInventoryReportAsync(
        Guid reportId, CancellationToken cancellationToken)
    {
        var report = await db.InventoryReports.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == reportId, cancellationToken);
        if (report is null) return null;

        await InventoryReportDetailMaterializer.EnsureAsync(db, report, cancellationToken);

        var jobName = await db.Jobs.AsNoTracking()
            .Where(item => item.Id == report.JobId)
            .Select(item => item.Name)
            .FirstOrDefaultAsync(cancellationToken);
        var rows = await db.InventoryReportDetails.AsNoTracking()
            .Where(item => item.ReportId == reportId)
            .OrderBy(item => item.Status)
            .ThenBy(item => item.QrCode)
            .ToListAsync(cancellationToken);
        var levelIds = rows.SelectMany(item => new[] { item.ExpectedShelfLevelId, item.DetectedShelfLevelId })
            .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();
        var levels = await (from level in db.ShelfLevels.AsNoTracking()
                            join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id
                            where levelIds.Contains(level.Id)
                            select new { level.Id, Shelf = shelf.Name, level.LevelNumber })
            .ToDictionaryAsync(item => item.Id, cancellationToken);

        var details = rows.Select(item =>
        {
            levels.TryGetValue(item.ExpectedShelfLevelId ?? Guid.Empty, out var expected);
            levels.TryGetValue(item.DetectedShelfLevelId ?? Guid.Empty, out var detected);
            return new InventoryReportDetailItem(
                item.Id,
                item.BookItemId,
                item.QrCode,
                item.ExpectedShelfLevelId,
                expected?.Shelf,
                expected?.LevelNumber,
                item.DetectedShelfLevelId,
                detected?.Shelf,
                detected?.LevelNumber,
                item.Status.ToString(),
                item.Result?.ToString());
        }).ToArray();

        return new InventoryReportDetailResponse(
            report.Id,
            report.JobId,
            jobName,
            ReadScopeType(report.ScopeContext),
            report.TotalShelves,
            report.TotalBooksScanned,
            report.TotalAvailable,
            report.TotalMisplaced,
            report.TotalMissing,
            report.CreatedAtUtc,
            ReadJson(report.Data),
            details,
            report.ScopeContext,
            report.TotalTilted,
            (int)report.Status);
    }

    public async Task<ReportPage<PatrolReportListItem>> GetPatrolReportsAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken,
        Guid? robotId = null,
        Guid? mapId = null,
        Guid? floorId = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null)
    {
        var source = db.PatrolReports.AsNoTracking();
        if (fromUtc.HasValue)
            source = source.Where(item => item.CreatedAtUtc >= fromUtc.Value);
        if (toUtc.HasValue)
            source = source.Where(item => item.CreatedAtUtc <= toUtc.Value);

        if (robotId.HasValue || mapId.HasValue || floorId.HasValue)
        {
            var jobIds = BuildFilteredJobIds(robotId, mapId, floorId);
            source = source.Where(item => jobIds.Contains(item.JobId));
        }

        var total = await source.CountAsync(cancellationToken);
        var reports = await source.OrderByDescending(item => item.CreatedAtUtc)
            .ThenByDescending(item => item.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var jobNames = await GetJobNamesAsync(reports.Select(item => item.JobId), cancellationToken);
        var items = reports.Select(report => new PatrolReportListItem(
            report.Id,
            report.JobId,
            jobNames.GetValueOrDefault(report.JobId),
            report.Status,
            report.CreatedAtUtc)).ToArray();
        return new ReportPage<PatrolReportListItem>(items, total, page, pageSize);
    }

    public async Task<PatrolReportDetailResponse?> GetPatrolReportAsync(
        Guid reportId, CancellationToken cancellationToken)
    {
        var report = await db.PatrolReports.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == reportId, cancellationToken);
        if (report is null) return null;
        var jobName = await db.Jobs.AsNoTracking()
            .Where(item => item.Id == report.JobId)
            .Select(item => item.Name)
            .FirstOrDefaultAsync(cancellationToken);
        return new PatrolReportDetailResponse(
            report.Id, report.JobId, jobName, report.Status, report.CreatedAtUtc, ReadJson(report.Data));
    }

    private static JsonElement? ReadJson(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            using var document = JsonDocument.Parse(value);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(value);
        }
    }

    private static string ReadScopeType(string scopeContext)
    {
        var context = ReadJson(scopeContext);
        if (context is { ValueKind: JsonValueKind.Object } value)
        {
            if (value.TryGetProperty("scope_type", out var scope) && scope.ValueKind == JsonValueKind.String)
                return scope.GetString() ?? string.Empty;
            if (value.TryGetProperty("scopeType", out scope) && scope.ValueKind == JsonValueKind.String)
                return scope.GetString() ?? string.Empty;
            return string.Empty;
        }
        return scopeContext;
    }

    private IQueryable<Guid> BuildFilteredJobIds(Guid? robotId, Guid? mapId, Guid? floorId)
    {
        var matchingJobs = db.Jobs.AsNoTracking();
        if (robotId.HasValue && robotId.Value != Guid.Empty)
            matchingJobs = matchingJobs.Where(j => j.RobotId == robotId.Value);
        if (mapId.HasValue && mapId.Value != Guid.Empty)
            matchingJobs = matchingJobs.Where(j => j.MapId == mapId.Value);
        if (floorId.HasValue && floorId.Value != Guid.Empty)
        {
            var floorMapIds = db.Maps.AsNoTracking()
                .Where(m => m.FloorId == floorId.Value)
                .Select(m => m.Id);
            matchingJobs = matchingJobs.Where(j => j.MapId.HasValue && floorMapIds.Contains(j.MapId.Value));
        }
        return matchingJobs.Select(j => j.Id);
    }

    private async Task<Dictionary<Guid, string>> GetJobNamesAsync(
        IEnumerable<Guid> jobIds, CancellationToken cancellationToken)
    {
        var ids = jobIds.Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, string>();
        return await db.Jobs.AsNoTracking()
            .Where(item => ids.Contains(item.Id))
            .Select(item => new { item.Id, item.Name })
            .ToDictionaryAsync(item => item.Id, item => item.Name, cancellationToken);
    }
}
