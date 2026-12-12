using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public record JobListItemResponse(
    Guid Id,
    string WorkflowName,
    string Status,
    string Priority,
    [property: JsonPropertyName("execution_mode")] string? ExecutionMode,
    DateTime CreatedAt);

public record JobListResponse(
    IReadOnlyList<JobListItemResponse> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);
