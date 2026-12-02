using System.Text.Json;
using LiBot.Domain.Job;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Persistence;

internal static class JobEventPersistence
{
    public static async Task<Guid> AppendJobStepDataAsync(
        LiBotDbContext db,
        Guid jobId,
        string eventType,
        string? data,
        CancellationToken cancellationToken)
    {
        var tasks = await db.JobTasks.Where(item => item.JobId == jobId)
            .OrderBy(item => item.SequenceNo).ToListAsync(cancellationToken);
        if (tasks.Count == 0)
            throw new InvalidOperationException($"Job '{jobId}' has no job task for its runtime data.");

        var taskIds = tasks.Select(item => item.Id).ToArray();
        var steps = await db.JobSteps.Where(item => taskIds.Contains(item.JobTaskId))
            .OrderBy(item => item.Sequence).ToListAsync(cancellationToken);
        var activeStepId = tasks.Select(item => ReadCurrentStepId(item.ExecutionState))
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        var step = activeStepId is null
            ? null
            : steps.FirstOrDefault(item => string.Equals(ReadStepId(item.Configuration), activeStepId,
                StringComparison.OrdinalIgnoreCase));
        step ??= steps.FirstOrDefault(item =>
            tasks.Any(task => task.Id == item.JobTaskId && string.Equals(task.Status, "Running", StringComparison.OrdinalIgnoreCase))
            && string.Equals(item.Status, "Running", StringComparison.OrdinalIgnoreCase));
        step ??= steps.FirstOrDefault();
        if (step is null)
            throw new InvalidOperationException($"Job '{jobId}' has no job step for its runtime data.");

        step.AppendRuntimeEventData(eventType, data);
        return Guid.NewGuid();
    }

    public static async Task<IReadOnlyList<string?>> GetEventDataAsync(
        LiBotDbContext db,
        Guid jobId,
        string eventType,
        CancellationToken cancellationToken)
    {
        var buffered = await (from step in db.JobSteps.AsNoTracking()
                              join task in db.JobTasks.AsNoTracking() on step.JobTaskId equals task.Id
                              where task.JobId == jobId && step.RuntimeData != null
                              orderby task.SequenceNo, step.Sequence
                              select step.RuntimeData).ToListAsync(cancellationToken);
        var result = new List<string?>();
        foreach (var payload in buffered)
            result.AddRange(ReadRuntimeData(payload, eventType));

        // Read legacy rows while older jobs remain in the database.
        var stored = await (from item in db.JobEvents.AsNoTracking()
                            join step in db.JobSteps.AsNoTracking() on item.JobStepId equals step.Id
                            join task in db.JobTasks.AsNoTracking() on step.JobTaskId equals task.Id
                            where task.JobId == jobId
                            orderby item.EventTimeUtc, item.Id
                            select item.Data).ToListAsync(cancellationToken);
        result.AddRange(stored.Select(JobEventDataEnvelope.Read)
            .Where(item => string.Equals(item.EventType, eventType, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Data));
        return result;
    }

    public static async Task<IReadOnlyList<string?>> GetWorkflowStepEventDataAsync(
        LiBotDbContext db,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var stored = await (from item in db.JobEvents.AsNoTracking()
                            join step in db.JobSteps.AsNoTracking() on item.JobStepId equals step.Id
                            join task in db.JobTasks.AsNoTracking() on step.JobTaskId equals task.Id
                            where task.JobId == jobId
                            orderby item.EventTimeUtc, item.Id
                            select new { item.Data, step.StepType }).ToListAsync(cancellationToken);

        return stored.Select(item => (Envelope: JobEventDataEnvelope.Read(item.Data), item.StepType))
            .Where(item => string.Equals(item.Envelope.EventType, "WORKFLOW_STEP", StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Envelope.EventType, item.StepType, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Envelope.Data)
            .ToArray();
    }

    private static IEnumerable<string?> ReadRuntimeData(string? value, string eventType)
    {
        if (string.IsNullOrWhiteSpace(value)) yield break;
        JsonDocument document;
        try { document = JsonDocument.Parse(value); }
        catch (JsonException) { yield break; }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array) yield break;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("event_type", out var type)
                    || type.ValueKind != JsonValueKind.String
                    || !string.Equals(type.GetString(), eventType, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!item.TryGetProperty("data", out var payload) || payload.ValueKind == JsonValueKind.Null)
                {
                    yield return null;
                    continue;
                }
                yield return payload.ValueKind == JsonValueKind.String
                    ? payload.GetString()
                    : payload.GetRawText();
            }
        }
    }

    private static string? ReadCurrentStepId(string? executionState)
    {
        if (string.IsNullOrWhiteSpace(executionState)) return null;
        try
        {
            using var document = JsonDocument.Parse(executionState);
            var root = document.RootElement;
            foreach (var property in new[] { "currentStep", "stepId", "current_step" })
                if (root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String)
                    return value.GetString();
        }
        catch (JsonException) { }
        return null;
    }

    private static string? ReadStepId(string configuration)
    {
        try
        {
            using var document = JsonDocument.Parse(configuration);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("id", out var id)
                && id.ValueKind == JsonValueKind.String
                    ? id.GetString()
                    : null;
        }
        catch (JsonException) { return null; }
    }
}
