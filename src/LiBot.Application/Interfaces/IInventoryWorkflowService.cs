using LiBot.Application.Models;
using System.Text.Json;

namespace LiBot.Application.Interfaces;

public interface IInventoryWorkflowService
{
    Task<InventoryWorkflowActionResponse> ExecuteAsync(
        InventoryWorkflowActionRequest request,
        bool simulation,
        CancellationToken cancellationToken);

    Task<InventoryWorkflowReportResponse?> GetReportAsync(
        Guid jobId,
        string execution_mode,
        CancellationToken cancellationToken);

    Task<InventoryWorkflowReportResponse> FinalizeAsync(Guid jobId, string execution_mode, JsonElement scope,
        bool requireComplete, CancellationToken cancellationToken);

    Task<InventoryWorkflowReportResponse> InitializeSimulationAsync(Guid jobId, JsonElement scope,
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
