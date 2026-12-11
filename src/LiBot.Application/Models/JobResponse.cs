
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public record JobResponse(Guid Id, Guid WorkflowId, string WorkflowName, string? Description, string Status,
    string Priority, DateTime CreatedAt, DateTime? StartedAt, DateTime? CompletedAt, Guid? RobotId, string? RobotName,
    [property: JsonPropertyName("execution_mode")] string? ExecutionMode = null, JsonElement? ScopeContext = null);
