using System.Text.Json;

namespace LiBot.Application.Models;

public record JobRequest(string? WorkflowId, string? RobotId, string? Priority, string? Name = null,
    string? Description = null, string? RuntimeId = null, JsonElement? InitialContext = null,
    string? MapId = null, string? ExecutionMode = null, JsonElement? ScopeContext = null);
