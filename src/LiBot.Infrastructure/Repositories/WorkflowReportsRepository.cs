using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class WorkflowReportsRepository(LiBotDbContext db) : IWorkflowReportsRepository
{
    public async Task<ReportPage<InventoryReportListItem>> GetInventoryReportsAsync(
        int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = from report in db.InventoryReports.AsNoTracking()
                    join job in db.Jobs.AsNoTracking() on report.JobId equals job.Id into jobs
                    from job in jobs.DefaultIfEmpty()
                    select new InventoryReportListItem(
                        report.Id,
                        report.JobId,
                        job == null ? null : job.Name,
                        report.ScopeType,
                        report.TotalShelves,
                        report.TotalBooksScanned,
                        report.TotalAvailable,
                        report.TotalMisplaced,
                        report.TotalMissing,
                        report.CreatedAtUtc);

        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(item => item.CreatedAtUtc)
            .ThenByDescending(item => item.ReportId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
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
                item.Status,
                ReadJson(item.Result));
        }).ToArray();

        return new InventoryReportDetailResponse(
            report.Id,
            report.JobId,
            jobName,
            report.ScopeType,
            report.TotalShelves,
            report.TotalBooksScanned,
            report.TotalAvailable,
            report.TotalMisplaced,
            report.TotalMissing,
            report.CreatedAtUtc,
            ReadJson(report.Data),
            details);
    }

    public async Task<ReportPage<PatrolReportListItem>> GetPatrolReportsAsync(
        int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = from report in db.PatrolReports.AsNoTracking()
                    join job in db.Jobs.AsNoTracking() on report.JobId equals job.Id into jobs
                    from job in jobs.DefaultIfEmpty()
                    select new PatrolReportListItem(
                        report.Id,
                        report.JobId,
                        job == null ? null : job.Name,
                        report.Status,
                        report.CreatedAtUtc);

        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(item => item.CreatedAtUtc)
            .ThenByDescending(item => item.ReportId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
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
}
