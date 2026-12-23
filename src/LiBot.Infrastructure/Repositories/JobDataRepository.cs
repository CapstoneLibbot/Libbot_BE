using System.Text.Json;
using System.Text.Json.Nodes;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Domain.Workflow;
using LiBot.Application.Workflow;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using RobotEntity = LiBot.Domain.Robot.Robot;

namespace LiBot.Infrastructure.Repositories;

public sealed class JobDataRepository(LiBotDbContext db) : IJobDataRepository
{
    public async Task<(IReadOnlyList<Job> Items, int TotalCount)> GetJobsPageAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken,
        string? status = null,
        Guid? robotId = null,
        Guid? mapId = null,
        string? search = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null)
    {
        var query = db.Jobs.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalizedStatus = status.Trim();
            query = query.Where(item => item.Status == normalizedStatus);
        }
        if (robotId.HasValue && robotId.Value != Guid.Empty)
            query = query.Where(item => item.RobotId == robotId.Value);
        if (mapId.HasValue && mapId.Value != Guid.Empty)
            query = query.Where(item => item.MapId == mapId.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(item => item.Name.Contains(term));
        }
        if (fromUtc.HasValue)
            query = query.Where(item => item.CreatedAtUtc >= fromUtc.Value);
        if (toUtc.HasValue)
            query = query.Where(item => item.CreatedAtUtc <= toUtc.Value);

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(item => item.CreatedAtUtc)
            .ThenByDescending(item => item.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return (items, totalCount);
    }

    public async Task<IReadOnlyList<Guid>> GetRunningJobIdsAsync(CancellationToken cancellationToken) =>
        await db.Jobs.AsNoTracking()
            .Where(item => item.Status == "Running")
            .OrderBy(item => item.StartedAtUtc)
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Job>> GetNonTerminalJobsAsync(CancellationToken cancellationToken)
    {
        return await db.Jobs
            .Where(item => item.Status == "Running" || item.Status == "Pending")
            .OrderByDescending(item => item.CreatedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public Task<Job?> GetJobAsync(Guid id, bool tracking, CancellationToken cancellationToken)
    {
        var query = tracking ? db.Jobs : db.Jobs.AsNoTracking();
        return query.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
    }

    public async Task<JobTask?> GetTaskAsync(Guid jobId, bool tracking, CancellationToken cancellationToken)
    {
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
        return job is null ? null : JobExecutionRuntime.GetOrAdd(job);
    }

    public Task<WorkflowDefinition?> GetWorkflowAsync(Guid id, bool tracking, CancellationToken cancellationToken)
    {
        var query = tracking ? db.Workflows : db.Workflows.AsNoTracking();
        return query.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
    }

    public Task<bool> JobExistsAsync(Guid id, CancellationToken cancellationToken) =>
        db.Jobs.AsNoTracking().AnyAsync(item => item.Id == id, cancellationToken);

    public Task<bool> WorkflowExistsAsync(Guid id, CancellationToken cancellationToken) =>
        db.Workflows.AsNoTracking().AnyAsync(item => item.Id == id, cancellationToken);

    public Task<bool> RobotExistsAsync(Guid id, CancellationToken cancellationToken) =>
        db.Robots.AsNoTracking().AnyAsync(item => item.Id == id, cancellationToken);

    public Task<Guid?> GetRobotIdByMapAsync(Guid mapId, CancellationToken cancellationToken) =>
        db.Robots.AsNoTracking()
            .Where(item => item.ReportedActiveMapId == mapId || item.DesiredActiveMapId == mapId)
            .OrderBy(item => item.Id).Select(item => (Guid?)item.Id).FirstOrDefaultAsync(cancellationToken);

    public async Task<Guid> GetOrCreateRobotIdForMapAsync(Guid mapId, string robotName,
        CancellationToken cancellationToken)
    {
        var existingId = await GetRobotIdByMapAsync(mapId, cancellationToken);
        if (existingId.HasValue)
            return existingId.Value;

        var serialNumber = "RUNTIME-REAL";
        var robot = await db.Robots.FirstOrDefaultAsync(
            item => item.SerialNumber == serialNumber,
            cancellationToken);
        if (robot is not null)
        {
            robot.SetDesiredActiveMap(mapId);
        }
        else
        {
            var model = await db.RobotModels.FirstOrDefaultAsync(
                item => item.Code == LiBot.Domain.Robot.RobotModel.DefaultModelCode,
                cancellationToken);
            if (model is null)
            {
                model = new LiBot.Domain.Robot.RobotModel(
                    LiBot.Domain.Robot.RobotModel.DefaultModelCode,
                    LiBot.Domain.Robot.RobotModel.DefaultCapabilitiesJson,
                    LiBot.Domain.Robot.RobotModel.DefaultParamsJson,
                    isActive: true,
                    id: LiBot.Domain.Robot.RobotModel.DefaultModelId);
                db.RobotModels.Add(model);
            }

            robot = new RobotEntity(model.Id, robotName, serialNumber);
            robot.SetDesiredActiveMap(mapId);
            db.Robots.Add(robot);
        }

        await db.SaveChangesAsync(cancellationToken);
        return robot.Id;
    }

    public Task<string?> GetRobotNameAsync(Guid id, CancellationToken cancellationToken) =>
        db.Robots.AsNoTracking().Where(item => item.Id == id).Select(item => item.Name).FirstOrDefaultAsync(cancellationToken);

    public Task<bool> MapExistsAsync(Guid id, CancellationToken cancellationToken) =>
        db.Maps.AsNoTracking().AnyAsync(item => item.Id == id, cancellationToken);

    public async Task CreateJobAsync(Job job, RobotWorkflowDocument workflowDocument,
        string? initialContext, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (job.WorkflowId != workflowDocument.WorkflowId)
            throw new InvalidOperationException("Job workflow id must match the workflow being created.");
        if (workflowDocument.Tasks.Count == 0 || workflowDocument.Tasks.Any(task => task.Steps.Count == 0))
            throw new InvalidOperationException("A job workflow must contain at least one step in every task.");
        job.SetScopeContext(initialContext);
        await db.Jobs.AddAsync(job, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        var templateSteps = await db.TaskSteps.AsNoTracking()
            .Where(item => item.WorkflowId == job.WorkflowId)
            .OrderBy(item => item.SequenceNo)
            .Select(item => new { item.Id, item.StepType })
            .ToListAsync(cancellationToken);
        var validStepIds = templateSteps.Select(item => item.Id).ToHashSet();
        foreach (var taskDocument in workflowDocument.Tasks.OrderBy(item => item.Sequence))
        {
            foreach (var step in taskDocument.Steps.OrderBy(item => item.Sequence))
            {
                var fkStepId = validStepIds.Contains(step.TaskStepId)
                    ? step.TaskStepId
                    : templateSteps.FirstOrDefault(item => string.Equals(item.StepType, step.Type, StringComparison.OrdinalIgnoreCase))?.Id
                      ?? templateSteps.FirstOrDefault()?.Id
                      ?? step.TaskStepId;
                await db.JobSteps.AddAsync(new JobStep(job.Id, fkStepId, step.Sequence, step.Type,
                    step.Configuration.GetRawText()), cancellationToken);
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<RobotWorkflowDocument?> GetRobotWorkflowDocumentAsync(Guid jobId,
        CancellationToken cancellationToken)
    {
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
        if (job is null) return null;
        var workflow = await db.Workflows.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == job.WorkflowId, cancellationToken);
        if (workflow is null) return null;
        var jobSteps = await db.JobSteps.AsNoTracking().Where(item => item.JobId == jobId)
            .OrderBy(item => item.Sequence).ThenBy(item => item.Id).ToListAsync(cancellationToken);
        if (jobSteps.Count == 0) return null;
        var taskDocuments = new List<RobotWorkflowTaskDocument>(jobSteps.Count);
        foreach (var step in jobSteps)
        {
            if (string.IsNullOrWhiteSpace(step.Configuration)) return null;
            try
            {
                using var configuration = JsonDocument.Parse(step.Configuration);
                if (configuration.RootElement.ValueKind != JsonValueKind.Object) return null;
                var stepDocument = new RobotWorkflowStepDocument(step.WorkflowStepId, step.Sequence, step.StepType,
                    configuration.RootElement.Clone());
                taskDocuments.Add(new RobotWorkflowTaskDocument(step.WorkflowStepId, step.Sequence,
                    ReadStepName(step.Configuration) ?? step.StepType, null, [stepDocument]));
            }
            catch (JsonException) { return null; }
        }

        return new RobotWorkflowDocument(1, workflow.Id, workflow.Name, workflow.Code ?? workflow.Type,
            taskDocuments);
    }

    public async Task<IReadOnlyList<JobStepWithEventsResponse>> GetJobStepsWithEventsAsync(Guid jobId,
        CancellationToken cancellationToken)
    {
        var steps = await db.JobSteps.AsNoTracking().Where(item => item.JobId == jobId)
            .OrderBy(item => item.Sequence).ThenBy(item => item.Id)
            .ToListAsync(cancellationToken);
        if (steps.Count == 0) return [];

        var stepIds = steps.Select(item => item.Id).ToArray();
        var events = await db.JobEvents.AsNoTracking().Where(item => stepIds.Contains(item.JobStepId))
            .OrderBy(item => item.EventTimeUtc).ThenBy(item => item.Id)
            .ToListAsync(cancellationToken);
        var eventsByStep = events.GroupBy(item => item.JobStepId).ToDictionary(
            group => group.Key,
            group => (IReadOnlyList<JobEventResponse>)group.Select(item =>
            {
                var (eventType, data) = JobEventDataEnvelope.Read(item.Data);
                return new JobEventResponse(item.Id, eventType, item.EventTimeUtc, ParseConfiguration(data));
            }).ToArray());

        return steps.Select(step => new JobStepWithEventsResponse(
            step.Id,
            step.WorkflowStepId,
            step.Sequence,
            step.StepType,
            step.Status,
            ParseConfiguration(step.Configuration),
            eventsByStep.GetValueOrDefault(step.Id, Array.Empty<JobEventResponse>())))
            .ToArray();
    }

    public async Task<IReadOnlyList<WorkflowStepResponse>> GetWorkflowStepsAsync(Guid workflowId,
        CancellationToken cancellationToken)
    {
        var rows = await (from step in db.TaskSteps.AsNoTracking()
                          where step.WorkflowId == workflowId
            orderby step.SequenceNo, step.Id
            select new { step.Id, step.SequenceNo, step.StepType, step.Name, step.Description, step.Configuration })
            .ToListAsync(cancellationToken);
        return rows.Select(row => new WorkflowStepResponse(row.Id, row.SequenceNo, row.StepType,
            ReadStepName(row.Configuration) ?? row.Name, ParseConfiguration(row.Configuration), row.Description)).ToList();
    }

    public async Task<string?> GetInitialContextAsync(Guid jobId, CancellationToken cancellationToken) =>
        await db.Jobs.AsNoTracking().Where(item => item.Id == jobId)
            .Select(item => item.ScopeContext)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<JobTask> CreateMissingJobTaskAsync(Guid jobId, Guid workflowId,
        CancellationToken cancellationToken)
    {
        var workflowSteps = await db.TaskSteps.AsNoTracking().Where(item => item.WorkflowId == workflowId)
            .OrderBy(item => item.SequenceNo).ToListAsync(cancellationToken);
        if (workflowSteps.Count == 0)
            throw new InvalidOperationException("The job workflow contains no configured steps.");
        var job = await db.Jobs.SingleAsync(item => item.Id == jobId, cancellationToken);
        var primaryJobTask = JobExecutionRuntime.GetOrAdd(job);
        var stepSequence = 0;
        foreach (var taskStep in workflowSteps)
        {
            var configuration = CompleteLegacyConfiguration(taskStep.Configuration, taskStep.Name,
                taskStep.StepType, taskStep.Id);
            await db.JobSteps.AddAsync(new JobStep(jobId, taskStep.Id, ++stepSequence,
                taskStep.StepType, configuration), cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        return primaryJobTask;
    }

    public Task<Guid?> GetPrimaryWorkflowTaskIdAsync(Guid workflowId, CancellationToken cancellationToken) =>
        db.TaskSteps.AsNoTracking().Where(item => item.WorkflowId == workflowId)
            .OrderBy(item => item.SequenceNo).Select(item => (Guid?)item.Id).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<string?>> GetWorkflowStepEventDataAsync(Guid jobId,
        CancellationToken cancellationToken) =>
        await JobEventPersistence.GetWorkflowStepEventDataAsync(db, jobId, cancellationToken);

    public async Task<bool> RecordWorkflowStepResultAsync(Guid jobId, string stepId, string status, string data,
        CancellationToken cancellationToken)
    {
        var steps = await db.JobSteps.Where(step => step.JobId == jobId).ToListAsync(cancellationToken);
        var workflowCode = await (from job in db.Jobs.AsNoTracking()
                                  join workflow in db.Workflows.AsNoTracking() on job.WorkflowId equals workflow.Id
                                  where job.Id == jobId select workflow.Code).FirstOrDefaultAsync(cancellationToken);
        var guidance = GuidanceWireDocument.IsGuidance(workflowCode);
        var jobStep = steps.FirstOrDefault(step => guidance
            ? ReadStepSequence(step.Configuration) == stepId
            : ReadStepId(step.Configuration) == stepId
                || (ReadStepId(step.Configuration) is null && step.Sequence.ToString() == stepId));
        if (jobStep is null)
        {
            if (stepId.StartsWith("__inventory_scan", StringComparison.Ordinal)
                || stepId.StartsWith("__return_to_wait", StringComparison.Ordinal)) return false;
            throw new InvalidOperationException($"Job '{jobId}' has no step with id '{stepId}'.");
        }

        jobStep.UpdateStatus(status.Equals("STEP_FAILED", StringComparison.OrdinalIgnoreCase) ? "Failed" : "Completed");
        var stepRunId = ReadStepRunId(data);
        var existingStepEvent = string.IsNullOrWhiteSpace(stepRunId)
            ? null
            : (await db.JobEvents.Where(item => item.JobStepId == jobStep.Id)
                    .OrderByDescending(item => item.EventTimeUtc).ThenByDescending(item => item.Id)
                    .ToListAsync(cancellationToken))
                .FirstOrDefault(item => string.Equals(item.EventType, jobStep.StepType, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(ReadStepRunId(JobEventDataEnvelope.Read(item.Data).Data), stepRunId, StringComparison.Ordinal));
        if (existingStepEvent is null)
            db.JobEvents.Add(new JobEvent(jobStep.Id, jobStep.StepType.ToUpperInvariant(), data));
        else
            existingStepEvent.ReplaceData(jobStep.StepType.ToUpperInvariant(), data);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task RecordChargingWorkflowCompletedAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var events = await JobEventPersistence.GetEventDataAsync(db, jobId, "CHARGING_WORKFLOW_COMPLETED", cancellationToken);
        if (events.Count != 0) return;
        await JobEventPersistence.AppendJobStepDataAsync(db, jobId, "CHARGING_WORKFLOW_COMPLETED",
            "{\"status\":\"SUCCEEDED\"}", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> HasCompletedChargingWorkflowAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var events = await JobEventPersistence.GetEventDataAsync(db, jobId, "CHARGING_WORKFLOW_COMPLETED", cancellationToken);
        return events.Count != 0;
    }

    public async Task PrepareJobForRetryAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
        if (job is not null) JobExecutionRuntime.GetOrAdd(job).PrepareForRetry();
        var steps = await db.JobSteps.Where(item => item.JobId == jobId).ToListAsync(cancellationToken);
        foreach (var step in steps) step.PrepareForRetry();
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<Job?> GetActiveJobForRobotAsync(Guid robotId, Guid excludeJobId, CancellationToken cancellationToken) =>
        db.Jobs.AsNoTracking()
            .FirstOrDefaultAsync(j => j.RobotId == robotId && j.Id != excludeJobId && j.Status == "Running", cancellationToken);

    public async Task MarkWorkflowStepRunningAsync(Guid jobId, string stepId, string? eventData, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(stepId)) return;
        var steps = await db.JobSteps.Where(step => step.JobId == jobId).ToListAsync(cancellationToken);
        if (steps.Count == 0) return;

        var target = steps.FirstOrDefault(step =>
            ReadStepSequence(step.Configuration) == stepId
            || ReadStepId(step.Configuration) == stepId
            || step.Sequence.ToString() == stepId);
        if (target is null) return;

        var wasRunning = string.Equals(target.Status, "Running", StringComparison.OrdinalIgnoreCase);
        foreach (var step in steps)
        {
            if (step.Id == target.Id)
            {
                if (!string.Equals(step.Status, "Completed", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(step.Status, "Failed", StringComparison.OrdinalIgnoreCase))
                {
                    step.UpdateStatus("Running");
                }
            }
            else if (string.Equals(step.Status, "Running", StringComparison.OrdinalIgnoreCase))
            {
                step.UpdateStatus("Completed");
            }
        }
        if (!wasRunning)
        {
            db.JobEvents.Add(new JobEvent(target.Id, "STEP_STARTED", eventData));
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetJobTaskStatusesAsync(Guid jobId, string status, CancellationToken cancellationToken)
    {
        var reports = await db.InventoryReports.Where(item => item.JobId == jobId).ToListAsync(cancellationToken);
        foreach (var report in reports) report.UpdateJobStatus(status);
        if (status is "Completed" or "Failed" or "Cancelled")
        {
            var patrolReports = await db.PatrolReports
                .Where(item => item.JobId == jobId)
                .ToListAsync(cancellationToken);
            if (patrolReports.Count > 0)
            {
                var scope = await db.Jobs.AsNoTracking().Where(item => item.Id == jobId)
                    .Select(item => item.ScopeContext).FirstOrDefaultAsync(cancellationToken);
                var captures = await JobEventPersistence.GetEventDataAsync(db, jobId, "PATROL_ENDPOINT_CAPTURE", cancellationToken);
                var observations = await JobEventPersistence.GetEventDataAsync(db, jobId, "PATROL_OBSERVATION", cancellationToken);
                var result = GetPatrolResult(status, scope, captures, observations);
                foreach (var report in patrolReports)
                {
                    JsonObject? data = null;
                    try { data = JsonNode.Parse(report.Data ?? "{}") as JsonObject; }
                    catch (JsonException) { }
                    data ??= new JsonObject();
                    data["status"] = result switch
                    {
                        PatrolReportStatus.Complete => "COMPLETED",
                        PatrolReportStatus.PartiallyCompleted => "PARTIAL",
                        _ => "FAILED"
                    };
                    report.Update(result, data.ToJsonString());
                }
            }
        }
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
        if (job is not null) JobExecutionRuntime.GetOrAdd(job).UpdateStatus(status);

        if (status is "Completed" or "Failed" or "Cancelled")
        {
            var steps = await db.JobSteps.Where(step => step.JobId == jobId).ToListAsync(cancellationToken);
            foreach (var step in steps)
            {
                var isEnd = string.Equals(step.StepType, "END", StringComparison.OrdinalIgnoreCase);
                if (string.Equals(step.Status, "Running", StringComparison.OrdinalIgnoreCase))
                {
                    var nextStepStatus = status == "Completed" ? "Completed" : "Failed";
                    step.UpdateStatus(nextStepStatus);
                    if (nextStepStatus == "Failed")
                    {
                        var reason = status == "Cancelled"
                            ? "Nhiệm vụ đã bị hủy."
                            : "Nhiệm vụ thất bại hoặc mất kết nối ở bước này.";
                        db.JobEvents.Add(new JobEvent(step.Id, "STEP_FAILED",
                            JsonSerializer.Serialize(new { error = reason })));
                    }
                }
                else if (string.Equals(step.Status, "Pending", StringComparison.OrdinalIgnoreCase))
                {
                    if (isEnd)
                    {
                        var endResult = ReadEndResultStatus(step.Configuration);
                        if (status == "Completed" && endResult is "SUCCEEDED" or "COMPLETED")
                            step.UpdateStatus("Completed");
                        else if (status == "Failed" && endResult == "FAILED")
                            step.UpdateStatus("Completed");
                        else
                            step.UpdateStatus("Skipped");
                    }
                    else
                    {
                        step.UpdateStatus("Skipped");
                    }
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static PatrolReportStatus GetPatrolResult(string jobStatus, string? scope,
        IReadOnlyList<string?> captures, IReadOnlyList<string?> observations)
    {
        var targetIds = new HashSet<Guid>();
        try
        {
            using var document = JsonDocument.Parse(scope ?? "{}");
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("target_endpoints", out var targets) && targets.ValueKind == JsonValueKind.Array)
                foreach (var target in targets.EnumerateArray())
                {
                    var value = target.ValueKind == JsonValueKind.Object
                        ? target.TryGetProperty("endpoint_id", out var endpoint) ? endpoint.ToString()
                            : target.TryGetProperty("id", out var id) ? id.ToString() : null
                        : target.ToString();
                    if (Guid.TryParse(value, out var parsed)) targetIds.Add(parsed);
                }
        }
        catch (JsonException) { }

        var capturedIds = new HashSet<Guid>();
        var hasImage = false;
        foreach (var (capture, isEndpoint) in captures.Select(item => (item, true)).Concat(observations.Select(item => (item, false))))
        {
            try
            {
                using var document = JsonDocument.Parse(capture ?? "{}");
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("upload_status", out var uploaded)
                    || uploaded.ValueKind != JsonValueKind.String
                    || !string.Equals(uploaded.GetString(), "UPLOADED", StringComparison.OrdinalIgnoreCase)
                    || !root.TryGetProperty("object_key", out var key) || key.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(key.GetString())) continue;
                hasImage = true;
                if (isEndpoint && root.TryGetProperty("endpoint_id", out var endpoint) && Guid.TryParse(endpoint.ToString(), out var id))
                    capturedIds.Add(id);
            }
            catch (JsonException) { }
        }
        if (!hasImage) return PatrolReportStatus.Fail;
        return string.Equals(jobStatus, "Completed", StringComparison.OrdinalIgnoreCase)
            && targetIds.Count > 0 && targetIds.IsSubsetOf(capturedIds)
            ? PatrolReportStatus.Complete : PatrolReportStatus.PartiallyCompleted;
    }

    public async Task AddJobTaskAsync(JobTask task, CancellationToken cancellationToken)
    {
        JobExecutionRuntime.Set(task);
        await Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    public async Task DeleteJobAsync(Job job, CancellationToken cancellationToken)
    {
        var jobStepIds = await db.JobSteps.Where(item => item.JobId == job.Id)
            .Select(item => item.Id).ToArrayAsync(cancellationToken);
        var inventoryReportIds = await db.InventoryReports.Where(item => item.JobId == job.Id)
            .Select(item => item.Id).ToArrayAsync(cancellationToken);
        db.JobEvents.RemoveRange(db.JobEvents.Where(item => jobStepIds.Contains(item.JobStepId)));
        db.InventoryReportDetails.RemoveRange(db.InventoryReportDetails.Where(item => inventoryReportIds.Contains(item.ReportId)));
        db.InventoryReports.RemoveRange(db.InventoryReports.Where(item => item.JobId == job.Id));
        db.PatrolReports.RemoveRange(db.PatrolReports.Where(item => item.JobId == job.Id));
        db.Feedback.RemoveRange(db.Feedback.Where(item => item.JobId == job.Id));
        db.JobSteps.RemoveRange(db.JobSteps.Where(item => item.JobId == job.Id));
        JobExecutionRuntime.Remove(job.Id);
        db.Jobs.Remove(job);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static System.Text.Json.JsonElement? ParseConfiguration(string? configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration)) return null;
        try { return JsonDocument.Parse(configuration).RootElement.Clone(); }
        catch (JsonException) { return JsonSerializer.SerializeToElement(configuration); }
    }

    private static string? ReadStepName(string? configuration)
    {
        var parsed = ParseConfiguration(configuration);
        return parsed is { ValueKind: JsonValueKind.Object } value
            && value.TryGetProperty("name", out var name)
            && name.ValueKind == JsonValueKind.String
                ? name.GetString()
                : null;
    }

    private static string? ReadStepId(string? configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration)) return null;
        try
        {
            using var document = JsonDocument.Parse(configuration);
            return document.RootElement.ValueKind == JsonValueKind.Object
                    && (document.RootElement.TryGetProperty("id", out var id)
                        || document.RootElement.TryGetProperty("sequence", out id))
                && id.ValueKind == JsonValueKind.String
                    ? id.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadStepSequence(string? configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration)) return null;
        try
        {
            using var document = JsonDocument.Parse(configuration);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && !document.RootElement.TryGetProperty("id", out _)
                && document.RootElement.TryGetProperty("sequence", out var sequence)
                && sequence.ValueKind == JsonValueKind.String ? sequence.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? ReadStepRunId(string? data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        try
        {
            using var document = JsonDocument.Parse(data);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("stepRunId", out var id)
                && id.ValueKind == JsonValueKind.String
                    ? id.GetString()
                    : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? ReadEndResultStatus(string? configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration)) return null;
        try
        {
            using var doc = JsonDocument.Parse(configuration);
            if (doc.RootElement.TryGetProperty("params", out var p)
                && p.TryGetProperty("result_status", out var r)
                && r.ValueKind == JsonValueKind.String)
                return r.GetString()?.Trim().ToUpperInvariant();
            return null;
        }
        catch (JsonException) { return null; }
    }

    private static string CompleteLegacyConfiguration(string? configuration, string taskName, string stepType, Guid stepId)
    {
        var root = string.IsNullOrWhiteSpace(configuration)
            ? new System.Text.Json.Nodes.JsonObject()
            : System.Text.Json.Nodes.JsonNode.Parse(configuration) as System.Text.Json.Nodes.JsonObject
              ?? new System.Text.Json.Nodes.JsonObject();
        root["id"] ??= stepId.ToString("N");
        root["name"] ??= taskName;
        root["type"] ??= stepType;
        return root.ToJsonString();
    }
}
