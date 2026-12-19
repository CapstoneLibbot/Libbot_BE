using System.Text.Json;

namespace LiBot.Application.Models;

public record JobRequest(string? WorkflowId, string? Priority, string? Name = null,
    string? Description = null, JsonElement? ScopeContext = null,
    Guid? RobotId = null, Guid? MapId = null);
