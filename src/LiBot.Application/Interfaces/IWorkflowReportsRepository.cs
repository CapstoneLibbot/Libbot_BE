using LiBot.Application.Models;

namespace LiBot.Application.Interfaces;

public interface IWorkflowReportsRepository
{
    Task<ReportPage<InventoryReportListItem>> GetInventoryReportsAsync(
        int page, int pageSize, CancellationToken cancellationToken);

    Task<InventoryReportDetailResponse?> GetInventoryReportAsync(
        Guid reportId, CancellationToken cancellationToken);

    Task<ReportPage<PatrolReportListItem>> GetPatrolReportsAsync(
        int page, int pageSize, CancellationToken cancellationToken);

    Task<PatrolReportDetailResponse?> GetPatrolReportAsync(
        Guid reportId, CancellationToken cancellationToken);
}
