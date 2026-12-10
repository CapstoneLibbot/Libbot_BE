using System.Text.Json;
using System.Text.Json.Nodes;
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
        var source = db.InventoryReports.AsNoTracking();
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
            report.ScopeType,
            report.TotalShelves,
            report.TotalBooksScanned,
            report.TotalAvailable,
            report.TotalMisplaced,
            report.TotalMissing,
            report.CreatedAtUtc)).ToArray();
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
        var source = db.PatrolReports.AsNoTracking();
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

    public async Task<bool?> ResolvePatrolObservationAsync(
        Guid reportId, Guid evidenceId, string resolutionStatus, CancellationToken cancellationToken)
    {
        var report = await db.PatrolReports.FirstOrDefaultAsync(item => item.Id == reportId, cancellationToken);
        if (report is null) return null;
        if (string.IsNullOrWhiteSpace(report.Data)) return false;

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(report.Data);
        }
        catch (JsonException)
        {
            return false;
        }

        if (root is not JsonObject rootObj || rootObj["observations"] is not JsonArray observations)
            return false;

        var targetId = evidenceId.ToString("D");
        JsonObject? matched = null;
        foreach (var node in observations)
        {
            if (node is not JsonObject obj) continue;
            var idStr = obj["evidence_id"]?.GetValue<string>();
            if (Guid.TryParse(idStr, out var parsed) && parsed == evidenceId
                || string.Equals(idStr, targetId, StringComparison.OrdinalIgnoreCase))
            {
                matched = obj;
                break;
            }
        }

        if (matched is null) return false;
        matched["resolution_status"] = resolutionStatus;
        matched["resolved_at_utc"] = string.Equals(resolutionStatus, "OPEN", StringComparison.OrdinalIgnoreCase)
            ? null
            : DateTime.UtcNow.ToString("O");

        report.UpdateData(rootObj.ToJsonString());
        await db.SaveChangesAsync(cancellationToken);
        return true;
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
