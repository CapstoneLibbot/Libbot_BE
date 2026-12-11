
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record NavigationGoalResponse([property: JsonPropertyName("execution_mode")] string ExecutionMode, string CommandId, string Status);
