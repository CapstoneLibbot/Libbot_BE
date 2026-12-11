
using LiBot.Domain.Enums;

namespace LiBot.Application.Models;

public record WorkflowWriteRequest(
    string Name,
    string? Description,
    string? Type,
    string? Code,
    WorkflowStatus? Status,
    IReadOnlyList<WorkflowStepWriteRequest>? Steps = null);
