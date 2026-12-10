
using System.Text.Json;

namespace LiBot.Application.Models;

public record WorkflowResponse(Guid Id, string Name, string? Description, string Type, string? Code, bool IsActive,
    IReadOnlyList<WorkflowTaskResponse> Tasks)
{
    public IReadOnlyList<WorkflowStepResponse> Steps => Tasks.OrderBy(task => task.Sequence)
        .SelectMany(task => task.Steps.OrderBy(step => step.Sequence)).ToArray();
}
