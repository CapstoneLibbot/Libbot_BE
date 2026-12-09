using LiBot.Domain.Enums;

namespace LiBot.Application.Models;

public sealed record WorkflowSummaryResponse(
    Guid Id,
    string Name,
    string? Description,
    string Type,
    string? Code,
    WorkflowStatus Status,
    bool IsActive,
    DateTime CreatedAt);

public sealed record WorkflowListResponse(
    IReadOnlyList<WorkflowSummaryResponse> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);
