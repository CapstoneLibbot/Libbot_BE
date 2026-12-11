using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public record JobRequest(string? WorkflowId, string? RobotId, string? Priority, string? Name = null,
    string? Description = null, JsonElement? InitialContext = null,
    string? MapId = null, [property: JsonPropertyName("execution_mode")] string? ExecutionMode = null, JsonElement? ScopeContext = null);
