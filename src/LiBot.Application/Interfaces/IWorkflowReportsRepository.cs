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

    Task<bool?> ResolvePatrolObservationAsync(
        Guid reportId, Guid evidenceId, string resolutionStatus, CancellationToken cancellationToken);
}
