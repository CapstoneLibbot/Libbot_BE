using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record GuidanceStartRequest(
    [property: JsonPropertyName("command")] string Command,
    [property: JsonPropertyName("job_id")] string JobId,
    [property: JsonPropertyName("initial_context")] IReadOnlyDictionary<string, object?> InitialContext,
    [property: JsonPropertyName("steps")] IReadOnlyList<JsonElement> Steps);
