using System.Text.Json;

namespace LiBot.Application.Models;

public sealed record JobStepsResponse(Guid JobId, IReadOnlyList<JobStepWithEventsResponse> Steps);

public sealed record JobStepWithEventsResponse(
    Guid Id,
    Guid WorkflowStepId,
    int Sequence,
    string StepType,
    string Status,
    JsonElement? Configuration,
    IReadOnlyList<JobEventResponse> Events);

public sealed record JobEventResponse(
    Guid Id,
    string EventType,
    DateTime EventTimeUtc,
    JsonElement? Data);
