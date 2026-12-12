using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record PatrolActionRequest(
    Guid JobId,
    [property: JsonPropertyName("execution_mode")] string ExecutionMode,
    string Action,
    JsonElement Payload,
    string IdempotencyKey);
