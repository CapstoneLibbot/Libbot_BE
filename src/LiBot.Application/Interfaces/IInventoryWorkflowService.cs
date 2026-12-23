using LiBot.Application.Models;
using System.Text.Json;

namespace LiBot.Application.Interfaces;

public interface IInventoryWorkflowService
{
    Task<InventoryWorkflowActionResponse> ExecuteAsync(
        InventoryWorkflowActionRequest request,
        CancellationToken cancellationToken);

    Task<InventoryWorkflowReportResponse?> GetReportAsync(
        Guid jobId,
        CancellationToken cancellationToken);

    Task<InventoryWorkflowReportResponse> FinalizeAsync(Guid jobId, JsonElement scope,
        bool requireComplete, CancellationToken cancellationToken);

    Task<InventoryReportReviewResult> ReviewReportAsync(
        Guid jobId,
        bool accept,
        string reviewedBy,
        string? note,
        CancellationToken cancellationToken);

    Task<InventoryReportReviewResult> ReviewReportItemsAsync(
        Guid jobId,
        InventoryReportReviewItemsRequest request,
        string reviewedBy,
        CancellationToken cancellationToken);
}

public sealed record InventoryReportReviewResult(
    Guid JobId,
    string ReviewStatus,
    string ReviewedBy,
    DateTimeOffset ReviewedAtUtc,
    int AppliedUpdates,
    string? Note);
