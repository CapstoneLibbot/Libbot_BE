
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record ArmRuntimeResponse([property: JsonPropertyName("execution_mode")] string ExecutionMode, string LeaseId, DateTimeOffset ExpiresAt);
