using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record PatrolObservationNotification(
    Guid JobId,
    Guid EvidenceId,
    string Category,
    string Severity,
    string Message,
    string? PathId,
    Guid? EndpointId,
    string? EndpointName,
    DateTime ObservedAtUtc);
