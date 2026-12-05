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

        var jobEvent = new JobEvent(step.Id, eventType?.Trim().ToUpperInvariant()!, data);
        db.JobEvents.Add(jobEvent);
        return jobEvent.Id;
    }

    public static async Task<IReadOnlyList<string?>> GetEventDataAsync(
        LiBotDbContext db,
        Guid jobId,
        string eventType,
        CancellationToken cancellationToken)
    {
        var stored = await (from item in db.JobEvents.AsNoTracking()
                            join step in db.JobSteps.AsNoTracking() on item.JobStepId equals step.Id
                            join task in db.JobTasks.AsNoTracking() on step.JobTaskId equals task.Id
                            where task.JobId == jobId
                            orderby item.EventTimeUtc, item.Id
                            select item.Data).ToListAsync(cancellationToken);
        return stored.Select(JobEventDataEnvelope.Read)
            .Where(item => string.Equals(item.EventType, eventType, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Data).ToArray();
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
