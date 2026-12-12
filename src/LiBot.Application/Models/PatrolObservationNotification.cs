using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record PatrolObservationNotification(
    Guid JobId,
    Guid EvidenceId,
    [property: JsonPropertyName("execution_mode")] string ExecutionMode,
    string Category,
    string Severity,
    string Message,
    string? PathId,
    Guid? EndpointId,
    string? EndpointName,
    DateTime ObservedAtUtc);
