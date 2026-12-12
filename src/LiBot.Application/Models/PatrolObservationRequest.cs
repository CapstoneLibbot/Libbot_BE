
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record PatrolObservationRequest(Guid JobId, [property: JsonPropertyName("execution_mode")] string ExecutionMode, JsonElement Observation);
