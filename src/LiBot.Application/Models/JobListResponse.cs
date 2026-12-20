using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public record JobListItemResponse(
    Guid Id,
    string Name,
    string WorkflowName,
    string Status,
    string Priority,
    Guid RobotId,
    Guid? MapId,
    DateTime CreatedAtUtc);

public record JobListResponse(
    IReadOnlyList<JobListItemResponse> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);
