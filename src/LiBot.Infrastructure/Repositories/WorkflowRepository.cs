using System.Text.Json.Nodes;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Workflow;
using LiBot.Domain.Workflow;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class WorkflowRepository(LiBotDbContext db) : IWorkflowRepository
{
    public async Task<IReadOnlyList<WorkflowSummaryResponse>> GetAllSummariesAsync(CancellationToken cancellationToken) =>
        await db.Workflows.AsNoTracking()
            .OrderByDescending(item => item.Status == LiBot.Domain.Enums.WorkflowStatus.Active)
            .ThenByDescending(item => item.CreateAt)
            .ThenBy(item => item.Name)
            .Select(item => new WorkflowSummaryResponse(
                item.Id,
                item.Name,
                item.Description,
                item.Type,
                item.Code,
                item.Status,
                item.CreateAt))
            .ToListAsync(cancellationToken);

    public async Task<(IReadOnlyList<WorkflowSummaryResponse> Items, int TotalCount)> GetPageAsync(
        int page,
        int pageSize,
        string? search,
        LiBot.Domain.Enums.WorkflowStatus? status,
        CancellationToken cancellationToken)
    {
        var query = db.Workflows.AsNoTracking();
        if (status.HasValue)
        {
            query = query.Where(item => item.Status == status.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(item =>
                item.Name.Contains(term) ||
                item.Type.Contains(term) ||
                (item.Code != null && item.Code.Contains(term)) ||
                (item.Description != null && item.Description.Contains(term)) ||
                item.Id.ToString().Contains(term));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(item => item.Status == LiBot.Domain.Enums.WorkflowStatus.Active)
            .ThenByDescending(item => item.CreateAt)
            .ThenBy(item => item.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(item => new WorkflowSummaryResponse(
                item.Id,
                item.Name,
                item.Description,
                item.Type,
                item.Code,
                item.Status,
                item.CreateAt))
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    public async Task<IReadOnlyList<WorkflowAggregate>> GetAllAsync(CancellationToken cancellationToken)
    {
        var workflows = await db.Workflows.AsNoTracking().OrderBy(item => item.Name).ToListAsync(cancellationToken);
        var ids = workflows.Select(item => item.Id).ToArray();
        var rows = await db.TaskSteps.AsNoTracking().Where(item => ids.Contains(item.WorkflowId))
            .OrderBy(item => item.SequenceNo).ToListAsync(cancellationToken);
        return workflows.Select(workflow => BuildAggregate(workflow,
            rows.Where(step => step.WorkflowId == workflow.Id).ToList())).ToList();
    }

    public async Task<WorkflowAggregate?> GetByIdAsync(Guid id, bool tracking, CancellationToken cancellationToken)
    {
        var workflow = tracking
            ? await db.Workflows.FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
            : await db.Workflows.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (workflow is null) return null;
        var stepsQuery = db.TaskSteps.Where(item => item.WorkflowId == id);
        var stepRows = await (tracking ? stepsQuery : stepsQuery.AsNoTracking())
            .OrderBy(item => item.SequenceNo).ToListAsync(cancellationToken);
        return BuildAggregate(workflow, stepRows);
    }

    private static WorkflowAggregate BuildAggregate(WorkflowDefinition workflow, IReadOnlyList<WorkflowStep> rows) =>
        new(workflow, rows.Select(WorkflowTask.FromStep).ToList(),
            rows.ToDictionary(step => step.Id, step => (IReadOnlyList<WorkflowStep>)new[] { step }));

    public async Task<bool> CreateAsync(WorkflowDefinition workflow, IReadOnlyList<WorkflowTaskWriteRequest> tasks,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync(cancellationToken);
        await ReplaceStepsAsync(workflow.Id, tasks, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> UpdateAsync(WorkflowDefinition workflow, IReadOnlyList<WorkflowTaskWriteRequest> tasks,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await TryUpdateStepsInPlaceAsync(workflow.Id, tasks, cancellationToken))
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        if (!await CanReplaceStepsAsync(workflow.Id, cancellationToken)) return false;
        await db.SaveChangesAsync(cancellationToken);
        await ReplaceStepsAsync(workflow.Id, tasks, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> ActivateAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken);
        var workflow = await db.Workflows.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (workflow is null) return false;

        if (!string.IsNullOrWhiteSpace(workflow.Code))
        {
            var activeWorkflows = await db.Workflows
                .Where(item => item.Code == workflow.Code && item.Status == Domain.Enums.WorkflowStatus.Active)
                .ToListAsync(cancellationToken);
            foreach (var activeWorkflow in activeWorkflows)
                if (activeWorkflow.Id != workflow.Id)
                    activeWorkflow.SetActive(false);
        }

        workflow.SetActive(true);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> UpdateStatusAsync(Guid id, LiBot.Domain.Enums.WorkflowStatus status,
        CancellationToken cancellationToken)
    {
        var workflow = await db.Workflows.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (workflow is null) return false;
        workflow.SetStatus(status);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var aggregate = await GetByIdAsync(id, tracking: true, cancellationToken);
        if (aggregate is null) return false;
        var stepIds = aggregate.Steps.Values.SelectMany(item => item).Select(item => item.Id).ToArray();
        if (await db.JobSteps.AnyAsync(item => stepIds.Contains(item.WorkflowStepId), cancellationToken)) return false;
        db.TaskSteps.RemoveRange(aggregate.Steps.Values.SelectMany(item => item));
        db.Workflows.Remove(aggregate.Workflow);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task ReplaceStepsAsync(Guid workflowId, IReadOnlyList<WorkflowTaskWriteRequest> tasks,
        CancellationToken cancellationToken)
    {
        var currentSteps = await db.TaskSteps.Where(item => item.WorkflowId == workflowId).ToListAsync(cancellationToken);
        db.TaskSteps.RemoveRange(currentSteps);
        await db.SaveChangesAsync(cancellationToken);
        var sequence = 0;
        foreach (var taskDraft in tasks.OrderBy(item => item.Sequence))
        {
            foreach (var step in taskDraft.Steps.OrderBy(item => item.Sequence))
            {
                var configuration = NormalizeStepConfiguration(step);
                db.TaskSteps.Add(new WorkflowStep(workflowId, step.Name ?? taskDraft.Name, step.Type, configuration, ++sequence, step.Description));
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> TryUpdateStepsInPlaceAsync(
        Guid workflowId,
        IReadOnlyList<WorkflowTaskWriteRequest> incomingTasks,
        CancellationToken cancellationToken)
    {
        var existingSteps = await db.TaskSteps.Where(item => item.WorkflowId == workflowId)
            .OrderBy(item => item.SequenceNo).ToListAsync(cancellationToken);
        var incoming = incomingTasks.OrderBy(item => item.Sequence)
            .SelectMany(task => task.Steps.OrderBy(step => step.Sequence)).ToList();
        if (existingSteps.Count != incoming.Count) return false;
        for (var i = 0; i < existingSteps.Count; i++)
            if (!string.Equals(existingSteps[i].StepType, incoming[i].Type.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;
        for (var i = 0; i < existingSteps.Count; i++)
        {
            var step = incoming[i];
            existingSteps[i].Update(step.Name ?? step.Type, step.Type, NormalizeStepConfiguration(step), step.Description);
        }

        return true;
    }

    private static string NormalizeStepConfiguration(WorkflowStepWriteRequest step)
    {
        var configuration = step.Configuration?.GetRawText();
        var configObject = string.IsNullOrWhiteSpace(configuration)
            ? new JsonObject()
            : JsonNode.Parse(configuration) as JsonObject
              ?? throw new InvalidOperationException($"Step '{step.Name}' configuration must be a JSON object.");
        if (configObject["params"] is JsonObject && configObject["sequence"] is JsonValue sequence)
        {
            if (sequence.TryGetValue<int>(out var number)) configObject["sequence"] = number.ToString();
        }
        else
        {
            configObject["id"] ??= string.IsNullOrWhiteSpace(step.Id) ? Guid.NewGuid().ToString("N") : step.Id;
            configObject["name"] ??= step.Name;
        }
        configObject["type"] ??= step.Type;
        return configObject.ToJsonString();
    }

    private async Task<bool> CanReplaceStepsAsync(Guid workflowId, CancellationToken cancellationToken)
    {
        var stepIds = await db.TaskSteps.Where(item => item.WorkflowId == workflowId)
            .Select(item => item.Id).ToArrayAsync(cancellationToken);
        return !await db.JobSteps.AnyAsync(item => stepIds.Contains(item.WorkflowStepId), cancellationToken);
    }
}
