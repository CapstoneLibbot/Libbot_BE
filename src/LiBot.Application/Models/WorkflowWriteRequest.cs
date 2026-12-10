
using System.Text.Json;

namespace LiBot.Application.Models;

public record WorkflowWriteRequest(string Name, string? Description, string? Type, bool? IsActive,
    IReadOnlyList<WorkflowTaskWriteRequest>? Tasks = null,
    IReadOnlyList<WorkflowStepWriteRequest>? Steps = null);
