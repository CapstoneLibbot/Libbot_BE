using System.Collections.Concurrent;
using LiBot.Domain.Job;

namespace LiBot.Infrastructure.Persistence;

// Execution metadata is process-local and is deliberately not persisted in the database.
internal static class JobExecutionRuntime
{
    private static readonly ConcurrentDictionary<Guid, JobTask> Executions = new();

    public static JobTask GetOrAdd(Job job) => Executions.GetOrAdd(job.Id,
        _ => new JobTask(job.Id, job.WorkflowId, 1, job.Name, job.ExecutionMode, job.Status));

    public static void Set(JobTask task) => Executions[task.JobId] = task;
    public static JobTask? Find(Guid jobId) => Executions.GetValueOrDefault(jobId);
    public static void Remove(Guid jobId) => Executions.TryRemove(jobId, out _);
}
