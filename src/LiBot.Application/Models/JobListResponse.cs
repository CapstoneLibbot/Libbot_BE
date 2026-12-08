namespace LiBot.Application.Models;

public record JobListItemResponse(
    Guid Id,
    string WorkflowName,
    string Status,
    string Priority,
    string? RuntimeId,
    DateTime CreatedAt);

public record JobListResponse(
    IReadOnlyList<JobListItemResponse> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);
