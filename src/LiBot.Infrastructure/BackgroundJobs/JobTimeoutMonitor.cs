using System.Text.Json;
using System.Text.Json.Nodes;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services.Robot;
using LiBot.Domain.Job;
using LiBot.Domain.Workflow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LiBot.Infrastructure.BackgroundJobs;

public sealed class JobTimeoutMonitor(
    IServiceScopeFactory scopeFactory,
    IRobotRuntimeService runtimes,
    IRobotCommandClient robotCommands,
    ILogger<JobTimeoutMonitor> logger,
    IPendingJobDispatcher? pendingJobs = null,
    IRobotSessionRegistry? sessions = null) : BackgroundService
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ProcessDataTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan WaitingTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan GeneralStepTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MissingExecutionGrace = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RobotCommandTimeout = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(ScanInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await ScanRunningJobsAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Job lifecycle monitor failed while scanning running jobs.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }

    private async Task ScanRunningJobsAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var jobData = scope.ServiceProvider.GetRequiredService<IJobDataService>();
        var runningJobIds = await jobData.GetRunningJobIdsAsync(cancellationToken);

        foreach (var jobId in runningJobIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await ProcessJobAsync(jobId, jobData, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Unable to recover running job {JobId}.", jobId);
            }
        }
    }

    private async Task ProcessJobAsync(Guid jobId, IJobDataService jobData, CancellationToken cancellationToken)
    {
        var job = await jobData.GetJobAsync(jobId, tracking: true, cancellationToken);
        if (job is null || job.Status != "Running") return;

        // Fail running job if dynamic robot has been OFFLINE for > 60 seconds
        if (job.RobotId != Guid.Empty && sessions?.Get(job.RobotId) is { } session
            && !string.Equals(session.ConnectionState, "ONLINE", StringComparison.OrdinalIgnoreCase))
        {
            var lastSeen = session.LastSeenAtUtc ?? DateTimeOffset.UtcNow;
            if (DateTimeOffset.UtcNow - lastSeen > TimeSpan.FromSeconds(60))
            {
                logger.LogWarning("Robot {RobotId} offline > 60s; failing running job {JobId}.", job.RobotId, jobId);
                job.Fail();
                await jobData.SetJobTaskStatusesAsync(jobId, "Failed", cancellationToken);
                await jobData.SaveChangesAsync(cancellationToken);
                return;
            }
        }

        var task = await jobData.GetTaskAsync(jobId, tracking: true, cancellationToken);
        if (task is null) return;

        var workflow = await jobData.GetWorkflowAsync(job.WorkflowId, tracking: false, cancellationToken);
        if (string.Equals(workflow?.Code, SystemWorkflowCodes.RobotReturnAndCharging, StringComparison.OrdinalIgnoreCase))
        {
            var steps = await jobData.GetJobStepsWithEventsAsync(jobId, cancellationToken);
            if (steps.Any(step => step.Events.Any(item => item.EventType == "CHARGING_WORKFLOW_COMPLETED"))) return;
        }

        var state = ParseState(task.ExecutionState);
        var executionStatus = ReadString(state, "status");
        if (string.Equals(executionStatus, "REPORT_PENDING", StringComparison.OrdinalIgnoreCase))
        {
            var terminalStatus = ReadString(state, "reportTerminalStatus") ?? "FAILED";
            await FinalizeAsync(job, task, state!, terminalStatus == "SUCCEEDED" ? "COMPLETED" : terminalStatus,
                ReadString(state, "reportTerminalError"), jobData, cancellationToken);
            return;
        }
        if (string.Equals(executionStatus, "CANCEL_REQUESTED", StringComparison.OrdinalIgnoreCase))
        {
            var requestedAtStr = ReadString(state, "cancelRequestedAt");
            if (DateTimeOffset.TryParse(requestedAtStr, out var requestedAt)
                && DateTimeOffset.UtcNow - requestedAt > TimeSpan.FromSeconds(30))
            {
                logger.LogWarning("Job {JobId} stayed CANCELLING > 30s; forcing CANCELLED.", jobId);
                await FinalizeAsync(job, task, state!, "CANCELLED",
                    ReadString(state, "cancelMessage") ?? "Hết thời gian chờ robot dừng (30s).",
                    jobData, cancellationToken);
                return;
            }
            await TryDispatchCancellationAsync(job, task, state!, jobData, cancellationToken);
            return;
        }

        var timeoutMessage = GetTimeoutMessage(job, task, state);
        if (timeoutMessage is null) return;

        state ??= new JsonObject
        {
            ["jobId"] = job.Id.ToString(),
        };
        var now = DateTimeOffset.UtcNow;
        state["status"] = "CANCEL_REQUESTED";
        state["cancelReason"] = "timeout";
        state["cancelMessage"] = timeoutMessage;
        state["cancelRequestedAt"] = now;
        state["updatedAt"] = now;
        task.UpdateExecutionState(state.ToJsonString());
        await jobData.SaveChangesAsync(cancellationToken);

        logger.LogWarning("Job {JobId} stopped reporting progress. Requesting robot cancellation: {Reason}",
            job.Id, timeoutMessage);
        await TryDispatchCancellationAsync(job, task, state, jobData, cancellationToken);
    }

    private string? GetTimeoutMessage(Job job, JobTask task, JsonObject? state)
    {
        var executionStatus = ReadString(state, "status");
        if (IsTerminal(executionStatus)) return null;

        var lastUpdatedAt = ReadDate(state, "updatedAt")
            ?? ToOffset(task.StartedAtUtc)
            ?? ToOffset(job.StartedAtUtc);
        if (lastUpdatedAt is null) return null;

        var normalizedStatus = executionStatus?.ToUpperInvariant();
        var stepType = ReadString(state, "currentStepType")?.ToUpperInvariant();
        var timeout = normalizedStatus == "WAITING"
            ? WaitingTimeout
            : string.Equals(stepType, "PROCESS_DATA", StringComparison.OrdinalIgnoreCase)
                || normalizedStatus is "ACCEPTED" or "STEP_COMPLETED" or "STEP_FAILED"
                    ? ProcessDataTimeout
                    : GeneralStepTimeout;

        var runtime = runtimes.Get(RobotRuntimeIds.Default);
        if (runtime is null || !runtime.Connected || runtime.Stale)
            timeout = TimeSpan.FromMinutes(2);

        var age = DateTimeOffset.UtcNow - lastUpdatedAt.Value;
        if (age < timeout) return null;

        var step = ReadString(state, "currentStepName") ?? ReadString(state, "currentStep") ?? "current step";
        if (runtime is null || !runtime.Connected || runtime.Stale)
            return $"Robot '{RobotRuntimeIds.Default}' disconnected while job was at {step}; progress was not reported for {Math.Max(1, (int)age.TotalMinutes)} minute(s).";

        return $"No execution progress was reported at {step} for {Math.Max(1, (int)age.TotalMinutes)} minute(s).";
    }

    private async Task TryDispatchCancellationAsync(
        Job job,
        JobTask task,
        JsonObject state,
        IJobDataService jobData,
        CancellationToken cancellationToken)
    {
        var runtime = runtimes.Get(RobotRuntimeIds.Default);
        if (runtime is null || !runtime.Connected || runtime.Stale) return;

        try
        {
            var cancelRequest = new { command = "cancel_workflow", job_id = job.Id.ToString() };
            using var response = await robotCommands.SendAsync(RobotRuntimeIds.Default, cancelRequest, cancellationToken, RobotCommandTimeout);

            if (HasStatus(response.RootElement, "accepted"))
            {
                var document = await jobData.GetRobotWorkflowDocumentAsync(job.Id, cancellationToken);
                var isInventory = document?.Steps.Any(step => step.TryGetProperty("output_mapping", out var mapping)
                    && mapping.ValueKind == JsonValueKind.Object && mapping.TryGetProperty("data.selected_shelf", out _)) == true;
                // Inventory must wait for the executing step to stop before summarizing scans.
                if (!isInventory) await FinalizeCancellationAsync(job, task, state, jobData, cancellationToken);
                return;
            }

            var robotState = await ReadRobotExecutionAsync(RobotRuntimeIds.Default, job.Id.ToString(), cancellationToken);
            if (robotState is null) return;

            var robotExecution = robotState.Value.TryGetProperty("execution", out var nestedExecution)
                && nestedExecution.ValueKind == JsonValueKind.Object ? nestedExecution : robotState.Value;
            var robotStatus = ReadString(robotExecution, "status")?.ToUpperInvariant();
            if (robotStatus is "CANCELLED" or "CANCELED")
            {
                var document = await jobData.GetRobotWorkflowDocumentAsync(job.Id, cancellationToken);
                var isInventory = document?.Steps.Any(step => step.TryGetProperty("output_mapping", out var mapping)
                    && mapping.ValueKind == JsonValueKind.Object && mapping.TryGetProperty("data.selected_shelf", out _)) == true;
                if (!isInventory || (robotExecution.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object))
                    await FinalizeCancellationAsync(job, task, state, jobData, cancellationToken);
            }
            else if (robotStatus is "COMPLETED" or "SUCCEEDED")
            {
                await FinalizeAsync(job, task, state, "COMPLETED", null, jobData, cancellationToken);
            }
            else if (robotStatus == "FAILED")
            {
                await FinalizeAsync(job, task, state, "FAILED",
                    ReadString(robotExecution, "last_error") ?? ReadString(robotExecution, "error")
                    ?? "The robot reported that this execution failed.", jobData, cancellationToken);
            }
            else if (IsExecutionMissing(robotState.Value)
                && DateTimeOffset.UtcNow - GetCancelRequestedAt(state) >= MissingExecutionGrace)
            {
                await FinalizeAsync(job, task, state, "FAILED",
                    "The robot no longer has this execution, so cancellation could not be confirmed.",
                    jobData, cancellationToken);
            }
        }
        catch (RobotCommandException exception)
        {
            logger.LogDebug(exception, "Robot did not acknowledge cancellation for job {JobId}; the request remains queued.", job.Id);
        }
    }

    private async Task<JsonElement?> ReadRobotExecutionAsync(
        string runtimeId,
        string jobId,
        CancellationToken cancellationToken)
    {
        try
        {
            var lookup = new { command = "get_execution", job_id = jobId };
            using var response = await robotCommands.SendAsync(runtimeId, lookup, cancellationToken, RobotCommandTimeout);
            return response.RootElement.Clone();
        }
        catch (RobotCommandException exception)
        {
            logger.LogDebug(exception, "Unable to read robot job {JobId} on {RuntimeId}.", jobId, runtimeId);
            return null;
        }
    }

    private async Task FinalizeCancellationAsync(
        Job job,
        JobTask task,
        JsonObject state,
        IJobDataService jobData,
        CancellationToken cancellationToken)
    {
        var cancelReason = ReadString(state, "cancelReason");
        var timeoutCancellation = string.Equals(cancelReason, "timeout", StringComparison.OrdinalIgnoreCase);
        var status = timeoutCancellation ? "FAILED" : "CANCELLED";
        var error = timeoutCancellation
            ? ReadString(state, "cancelMessage") ?? "The workflow stopped responding and was stopped by the watchdog."
            : null;
        await FinalizeAsync(job, task, state, status, error, jobData, cancellationToken);
    }

    private async Task FinalizeAsync(
        Job job,
        JobTask task,
        JsonObject state,
        string status,
        string? error,
        IJobDataService jobData,
        CancellationToken cancellationToken)
    {
        if (job.Status != "Running") return;

        var document = await jobData.GetRobotWorkflowDocumentAsync(job.Id, cancellationToken);
        var localInventory = document?.Steps.Any(step =>
            step.TryGetProperty("output_mapping", out var mapping) && mapping.ValueKind == JsonValueKind.Object
            && mapping.TryGetProperty("data.selected_shelf", out _)) == true;
        if (localInventory)
        {
            state["status"] = "REPORT_PENDING";
            state["reportTerminalStatus"] = status;
            state["reportTerminalError"] = error;
            state["updatedAt"] = DateTimeOffset.UtcNow;
            task.UpdateExecutionState(state.ToJsonString());
            await jobData.SaveChangesAsync(cancellationToken);
            using var scope = scopeFactory.CreateScope();
            var inventory = scope.ServiceProvider.GetRequiredService<IInventoryWorkflowService>();
            using var context = JsonDocument.Parse(job.ScopeContext);
            try
            {
                await inventory.FinalizeAsync(job.Id, context.RootElement,
                    status is "COMPLETED" or "SUCCEEDED", cancellationToken);
            }
            catch (InvalidOperationException ex)
            {
                logger.LogWarning(ex, "Inventory incomplete for job {JobId}; marking job FAILED.", job.Id);
                status = "FAILED";
                error = ex.Message;
                await inventory.FinalizeAsync(job.Id, context.RootElement, false, cancellationToken);
            }
        }

        var workflow = await jobData.GetWorkflowAsync(job.WorkflowId, tracking: false, cancellationToken);
        var keepChargingRunning = status == "COMPLETED"
            && string.Equals(workflow?.Code, SystemWorkflowCodes.RobotReturnAndCharging, StringComparison.OrdinalIgnoreCase);
        if (keepChargingRunning) await jobData.RecordChargingWorkflowCompletedAsync(job.Id, cancellationToken);
        if (job.Status is not ("Completed" or "Failed" or "Cancelled")) switch (status)
        {
            case "CANCELLED": job.Cancel(); break;
            case "COMPLETED": if (!keepChargingRunning) job.Complete(); break;
            default: job.Fail(); status = "FAILED"; break;
        }
        else if (!string.Equals(job.Status, status == "COMPLETED" ? "Completed" : status, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Pending report result conflicts with the terminal job status.");

        state["status"] = status;
        state["error"] = error;
        state.Remove("reportTerminalStatus");
        state.Remove("reportTerminalError");
        state["updatedAt"] = DateTimeOffset.UtcNow;
        if (status == "CANCELLED") state["cancelConfirmedAt"] = DateTimeOffset.UtcNow;
        else state.Remove("cancelConfirmedAt");
        try { task.Complete(); } catch (InvalidOperationException) { }
        task.UpdateExecutionState(state.ToJsonString());
        var taskStatus = status switch
        {
            "CANCELLED" => "Cancelled",
            "COMPLETED" => "Completed",
            _ => "Failed",
        };
        await jobData.SetJobTaskStatusesAsync(job.Id, taskStatus, cancellationToken);
        if (status == "COMPLETED" && !keepChargingRunning)
            pendingJobs?.RequestDispatch(job.RobotId, "real", string.Empty);

        logger.LogInformation("Finalized job {JobId} as {Status} after execution recovery.", job.Id, status);
    }

    private static bool IsExecutionMissing(JsonElement root)
    {
        if (!string.Equals(ReadString(root, "status"), "error", StringComparison.OrdinalIgnoreCase)) return false;
        var message = ReadString(root, "message");
        return message?.Contains("not found", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static bool HasStatus(JsonElement root, string status) =>
        string.Equals(ReadString(root, "status"), status, StringComparison.OrdinalIgnoreCase);

    private static string? ReadString(JsonObject? value, string key) =>
        value?[key] is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text) ? text : null;

    private static string? ReadString(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item)
        && item.ValueKind == JsonValueKind.String ? item.GetString() : null;

    private static DateTimeOffset? ReadDate(JsonObject? value, string key)
    {
        var text = ReadString(value, key);
        return DateTimeOffset.TryParse(text, out var parsed) ? parsed : null;
    }

    private static DateTimeOffset GetCancelRequestedAt(JsonObject state) =>
        ReadDate(state, "cancelRequestedAt") ?? ReadDate(state, "updatedAt") ?? DateTimeOffset.UtcNow;

    private static DateTimeOffset? ToOffset(DateTime? value) =>
        value.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)) : null;

    private static JsonObject? ParseState(string? executionState)
    {
        if (string.IsNullOrWhiteSpace(executionState)) return null;
        try
        {
            return JsonNode.Parse(executionState) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsTerminal(string? status) =>
        status is not null
        && status.ToUpperInvariant() is ("SUCCEEDED" or "COMPLETED" or "FAILED" or "CANCELLED" or "CANCELED");
}
