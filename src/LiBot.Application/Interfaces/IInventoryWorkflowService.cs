using LiBot.Application.Models;

namespace LiBot.Application.Interfaces;

public interface IInventoryWorkflowService
{
    Task<InventoryWorkflowActionResponse> ExecuteAsync(
        InventoryWorkflowActionRequest request,
        bool simulation,
        CancellationToken cancellationToken);

    Task<InventoryWorkflowReportResponse?> GetReportAsync(
        Guid jobId,
        string runtimeId,
        CancellationToken cancellationToken);

    Task<InventoryReportReviewResult> ReviewReportAsync(
        Guid jobId,
        bool accept,
        string reviewedBy,
        string? note,
        CancellationToken cancellationToken);
}

public sealed record InventoryReportReviewResult(
    Guid JobId,
    string ReviewStatus,
    string ReviewedBy,
    DateTimeOffset ReviewedAtUtc,
    int AppliedUpdates,
    string? Note);
