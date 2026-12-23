
using LiBot.Domain.Enums;

namespace LiBot.Application.Models;

public record WorkflowResponse(
    Guid Id,
    string Name,
    string? Description,
    string Type,
    string? Code,
    WorkflowStatus Status,
    IReadOnlyList<WorkflowStepResponse> Steps,
    DateTime? CreatedAt = null);
