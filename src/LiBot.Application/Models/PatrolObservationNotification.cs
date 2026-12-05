namespace LiBot.Application.Models;

public sealed record PatrolObservationNotification(
    Guid JobId,
    Guid EvidenceId,
    string RuntimeId,
    string Category,
    string Severity,
    string Message,
    string? ExecutionId,
    string? PathId,
    Guid? EndpointId,
    string? EndpointName,
    DateTime ObservedAtUtc);
