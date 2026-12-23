using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class GuidanceWorkflowRepository(LiBotDbContext db) : IGuidanceWorkflowRepository
{
    public async Task<IReadOnlyList<GuidanceWorkflowSnapshot>> GetActiveWorkflowsAsync(
        string workflowType,
        CancellationToken cancellationToken)
    {
        var workflows = await db.Workflows
            .AsNoTracking()
            .Where(item => item.Code == workflowType && item.Status == WorkflowStatus.Active)
            .OrderBy(item => item.Id)
            .Take(2)
            .ToListAsync(cancellationToken);

        var snapshots = new List<GuidanceWorkflowSnapshot>(workflows.Count);
        foreach (var workflow in workflows)
        {
            var steps = await db.TaskSteps.AsNoTracking().Where(item => item.WorkflowId == workflow.Id)
                .OrderBy(item => item.SequenceNo).ToListAsync(cancellationToken);

            snapshots.Add(new GuidanceWorkflowSnapshot(
                workflow.Id,
                workflow.Code ?? workflow.Type,
                workflow.Name,
                steps.Select(step => new GuidanceWorkflowTaskSnapshot(
                    step.Id, step.Name, step.SequenceNo,
                    [new GuidanceTaskStepSnapshot(step.Id, step.SequenceNo, step.StepType, step.Configuration, step.CreatedAtUtc)]))
                    .ToList()));
        }

        return snapshots;
    }

    public async Task CreateExecutionAsync(
        Job job,
        JobTask jobTask,
        RobotWorkflowDocument workflowDocument,
        string initialContext,
        CancellationToken cancellationToken)
    {
        job.SetScopeContext(initialContext);
        db.Jobs.Add(job);
        if (job.WorkflowId != workflowDocument.WorkflowId)
            throw new InvalidOperationException("Job workflow id does not match the execution workflow id.");
        if (workflowDocument.Tasks.Count == 0 || workflowDocument.Tasks.Any(task => task.Steps.Count == 0))
            throw new InvalidOperationException("A guidance workflow must have at least one step in every task.");

        var templateSteps = await db.TaskSteps.AsNoTracking()
            .Where(item => item.WorkflowId == job.WorkflowId)
            .OrderBy(item => item.SequenceNo)
            .Select(item => new { item.Id, item.StepType })
            .ToListAsync(cancellationToken);
        var validStepIds = templateSteps.Select(item => item.Id).ToHashSet();

        var stepSequence = 0;
        foreach (var taskDocument in workflowDocument.Tasks.OrderBy(item => item.Sequence))
        {
            foreach (var step in taskDocument.Steps.OrderBy(item => item.Sequence))
            {
                var fkStepId = validStepIds.Contains(step.TaskStepId)
                    ? step.TaskStepId
                    : templateSteps.FirstOrDefault(item => string.Equals(item.StepType, step.Type, StringComparison.OrdinalIgnoreCase))?.Id
                      ?? templateSteps.FirstOrDefault()?.Id
                      ?? step.TaskStepId;
                db.JobSteps.Add(new JobStep(job.Id, fkStepId, ++stepSequence, step.Type,
                    step.Configuration.GetRawText()));
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        JobExecutionRuntime.Set(jobTask);
    }

    public Task<Job?> GetJobAsync(Guid jobId, CancellationToken cancellationToken) =>
        db.Jobs.FirstOrDefaultAsync(job => job.Id == jobId, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);
}
