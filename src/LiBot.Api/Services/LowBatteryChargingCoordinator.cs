using System.Collections.Concurrent;
using System.Text.Json;
using LiBot.Api.Hubs;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services.Robot;
using LiBot.Application.Services.Workflow;
using LiBot.Application.Workflow;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using System.Threading.Channels;

namespace LiBot.Api.Services;

public sealed class LowBatteryChargingCoordinator(
    IServiceScopeFactory scopeFactory,
    IRobotCommandClient robotCommands,
    IHubContext<RobotHub> hub,
    IConfiguration configuration,
    ILogger<LowBatteryChargingCoordinator> logger) : BackgroundService, IRobotTelemetryUpdatedHandler
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AlertRepeatInterval = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, RuntimeEpisode> _episodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Channel<(string ExecutionMode, RobotTelemetryRequest Telemetry)> _telemetryQueue =
        Channel.CreateUnbounded<(string ExecutionMode, RobotTelemetryRequest Telemetry)>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

    public Task OnTelemetryUpdatedAsync(
        string execution_mode,
        RobotTelemetryRequest telemetry)
    {
        if (!Guid.TryParse(execution_mode, out _)
            || telemetry.IsCharging
            || telemetry.Battery is not double battery
            || !double.IsFinite(battery)
            || battery is < 0 or > 100)
            return Task.CompletedTask;

        _telemetryQueue.Writer.TryWrite((execution_mode, telemetry));
        return Task.CompletedTask;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var item in _telemetryQueue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ProcessTelemetryAsync(item.ExecutionMode, item.Telemetry, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Low-battery telemetry processing failed.");
            }
        }
    }

    private async Task ProcessTelemetryAsync(
        string execution_mode,
        RobotTelemetryRequest telemetry,
        CancellationToken cancellationToken)
    {
        var battery = telemetry.Battery!.Value;
        if (!Guid.TryParse(execution_mode, out var robotId))
            return;

        var robotKey = robotId.ToString("D");
        var episode = _episodes.GetOrAdd(robotKey, _ => new RuntimeEpisode());
        await episode.Gate.WaitAsync(cancellationToken);
        try
        {
            if (!Guid.TryParse(telemetry.ActiveMapId, out var mapId))
            {
                await NotifyBlockedAsync(episode, robotId, battery, "Robot telemetry does not identify its active map.", cancellationToken);
                return;
            }

            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LiBotDbContext>();
            var workflows = scope.ServiceProvider.GetRequiredService<IWorkflowManagementService>();
            var jobData = scope.ServiceProvider.GetRequiredService<IJobDataRepository>();

            var robotConfig = await (
                from r in db.Robots.AsNoTracking()
                join m in db.RobotModels.AsNoTracking() on r.ModelId equals m.Id
                where r.Id == robotId
                select new { m.Capabilities, m.DefaultParams, r.ParamOverrides }
            ).FirstOrDefaultAsync(cancellationToken);

            if (robotConfig is null)
            {
                episode.Triggered = false;
                episode.NextAttemptAt = DateTimeOffset.MinValue;
                episode.LastAlertReason = null;
                return;
            }

            var capabilities = LiBot.Domain.Robot.RobotModel.ParseCapabilities(robotConfig.Capabilities);
            var effectiveParams = LiBot.Domain.Robot.RobotModel.MergeParams(robotConfig.DefaultParams, robotConfig.ParamOverrides);
            var batteryThreshold = (double)effectiveParams.BatteryLowPct;

            // Hysteresis +5%: prevent rapid re-triggering around threshold.
            if (battery > batteryThreshold + 5.0)
            {
                episode.Triggered = false;
                episode.ParkedWhileWaitingCharger = false;
                episode.NextAttemptAt = DateTimeOffset.MinValue;
                episode.LastAlertReason = null;
                return;
            }
            if (battery > batteryThreshold)
            {
                return;
            }
            if (episode.Triggered)
                return;

            var now = DateTimeOffset.UtcNow;
            if (now < episode.NextAttemptAt)
                return;

            var preconditionError = !string.Equals(telemetry.LocalizationState, "LOCALIZED", StringComparison.OrdinalIgnoreCase)
                ? "Robot must be localized before automatic charging can start."
                : !telemetry.NavigationReady
                    ? "Nav2 is not ready for automatic charging."
                    : null;
            if (preconditionError is not null)
            {
                await NotifyBlockedAsync(episode, robotId, battery, preconditionError, cancellationToken);
                return;
            }

            var chargingWorkflowId = await db.Workflows.AsNoTracking()
                .Where(item => item.Code == LiBot.Domain.Workflow.SystemWorkflowCodes.RobotReturnAndCharging && item.Status == WorkflowStatus.Active)
                .Select(item => (Guid?)item.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (chargingWorkflowId is Guid existingWorkflowId)
            {
                var activeJob = await db.Jobs.AsNoTracking()
                    .Where(item => item.RobotId == robotId && item.WorkflowId == existingWorkflowId
                        && (item.Status == "Pending" || item.Status == "Running"))
                    .OrderByDescending(item => item.CreatedAtUtc)
                    .Select(item => new { item.Id, item.Status })
                    .FirstOrDefaultAsync(cancellationToken);
                if (activeJob is not null)
                {
                    var existingTask = await jobData.GetTaskAsync(activeJob.Id, tracking: false, cancellationToken);
                    if (existingTask?.IsDispatched == true)
                    {
                        episode.Triggered = true;
                        await PublishAutoChargeStartedAsync(new
                        {
                            jobId = activeJob.Id,
                            robotId,
                            workflowId = existingWorkflowId,
                            batteryPercent = battery,
                            chargerEndpointId = (Guid?)null,
                            status = existingTask.Status.ToUpperInvariant(),
                            queued = existingTask.Status == "Pending"
                        }, cancellationToken);
                        return;
                    }

                    if (activeJob.Status == "Pending")
                    {
                        var abandonedJob = await jobData.GetJobAsync(activeJob.Id, tracking: true, cancellationToken);
                        if (abandonedJob is not null) abandonedJob.Fail();
                        if (existingTask is not null)
                        {
                            var abandonedTask = await jobData.GetTaskAsync(activeJob.Id, tracking: true, cancellationToken);
                            abandonedTask?.UpdateExecutionState(JsonSerializer.Serialize(new
                            {
                                jobId = activeJob.Id,
                                robotId,
                                status = "FAILED",
                                error = "Automatic charging dispatch was interrupted before a robot execution was recorded.",
                                updatedAt = DateTime.UtcNow
                            }));
                        }
                        await jobData.SaveChangesAsync(cancellationToken);
                    }
                    else
                    {
                        episode.Triggered = true;
                        await NotifyBlockedAsync(episode, robotId, battery,
                            "An active charging job has no execution id. Automatic movement is paused to avoid creating a duplicate.",
                            cancellationToken);
                        return;
                    }
                }
            }

            var chargers = await db.Endpoints.AsNoTracking()
                .Where(item => item.MapId == mapId && item.IsActive && item.EndpointType == "CHARGER")
                .OrderBy(item => item.Name)
                .Select(item => new { item.Id, item.Name, item.PositionX, item.PositionY, item.Theta })
                .ToListAsync(cancellationToken);
            if (chargers.Count == 0)
            {
                await NotifyBlockedAsync(episode, robotId, battery,
                    "The active map has no active CHARGER endpoint. Add one before automatic charging can move the robot.",
                    cancellationToken);
                return;
            }

            var busyChargerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (chargingWorkflowId is Guid activeChargingWfId)
            {
                var otherChargingContexts = await db.Jobs.AsNoTracking()
                    .Where(j => j.MapId == mapId
                        && j.RobotId != robotId
                        && j.WorkflowId == activeChargingWfId
                        && (j.Status == "Running" || j.Status == "Pending"))
                    .Select(j => j.ScopeContext)
                    .ToListAsync(cancellationToken);

                foreach (var ctx in otherChargingContexts)
                {
                    if (string.IsNullOrWhiteSpace(ctx)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(ctx);
                        if (doc.RootElement.TryGetProperty("charger_endpoint_id", out var cid)
                            && cid.ValueKind == JsonValueKind.String
                            && !string.IsNullOrWhiteSpace(cid.GetString()))
                        {
                            busyChargerIds.Add(cid.GetString()!);
                        }
                    }
                    catch (JsonException ex)
                    {
                        logger.LogDebug(ex, "Ignoring malformed ScopeContext JSON while checking busy chargers.");
                    }
                }
            }

            var charger = chargers.FirstOrDefault(c => !busyChargerIds.Contains(c.Id.ToString()));
            if (charger is null)
            {
                var park = await db.Endpoints.AsNoTracking()
                    .Where(item => item.MapId == mapId && item.IsActive && item.EndpointType == "PARK")
                    .OrderBy(item => item.Name)
                    .Select(item => new { item.Id, item.Name, item.PositionX, item.PositionY, item.Theta })
                    .FirstOrDefaultAsync(cancellationToken);
                if (park is not null && !episode.ParkedWhileWaitingCharger)
                {
                    episode.ParkedWhileWaitingCharger = true;
                    try
                    {
                        await robotCommands.SendAsync(robotKey, new
                        {
                            command = "navigate_to_pose",
                            robot_id = robotKey,
                            map_id = mapId,
                            x = park.PositionX,
                            y = park.PositionY,
                            theta = park.Theta
                        }, cancellationToken, TimeSpan.FromSeconds(5));
                    }
                    catch (Exception parkEx)
                    {
                        logger.LogWarning(parkEx, "Could not park robot {RobotId} while waiting for charger.", robotId);
                    }
                }
                await NotifyBlockedAsync(episode, robotId, battery,
                    park is not null
                        ? $"All CHARGER endpoints are occupied. Robot is waiting at PARK '{park.Name}' until a charger becomes free."
                        : "All CHARGER endpoints are occupied. Waiting for a charger to become free.",
                    cancellationToken);
                return;
            }
            episode.ParkedWhileWaitingCharger = false;

            // Preempt any non-charging running job on this robot before starting auto-charge.
            var runningNonChargingJobs = await db.Jobs
                .Where(j => j.RobotId == robotId && j.Status == "Running"
                    && (chargingWorkflowId == null || j.WorkflowId != chargingWorkflowId.Value))
                .ToListAsync(cancellationToken);
            foreach (var running in runningNonChargingJobs)
            {
                running.Cancel();
                try
                {
                    await robotCommands.SendAsync(robotKey, new
                    {
                        command = "cancel_workflow",
                        job_id = running.Id
                    }, cancellationToken, TimeSpan.FromSeconds(5));
                }
                catch (Exception cancelEx)
                {
                    logger.LogWarning(cancelEx, "Could not cancel running job {JobId} before auto-charge.", running.Id);
                }
            }
            if (runningNonChargingJobs.Count > 0)
                await db.SaveChangesAsync(cancellationToken);

            var workflow = chargingWorkflowId is Guid workflowId
                ? await workflows.GetByIdAsync(workflowId, cancellationToken)
                : null;
            if (workflow is null)
            {
                var created = await workflows.CreateFromTemplateAsync(
                    "robot-return-charging",
                    new WorkflowTemplateCreateRequest("Robot Return & Charging"),
                    cancellationToken);
                if (created.Status != WorkflowOperationStatus.Success || created.Value is null)
                {
                    await NotifyBlockedAsync(episode, robotId, battery,
                        created.Message ?? "The automatic charging workflow could not be registered.", cancellationToken);
                    return;
                }
                workflow = created.Value;
            }

            JsonElement preflight;
            try
            {
                using var response = await robotCommands.SendAsync(robotKey, new
                {
                    command = "preflight_workflow",
                    robot_id = robotKey,
                    require_hardware = false,
                    allow_active_workflow = true
                }, cancellationToken);
                preflight = response.RootElement.Clone();
            }
            catch (RobotCommandException exception)
            {
                await NotifyBlockedAsync(episode, robotId, battery, $"Robot preflight failed: {exception.Message}", cancellationToken);
                return;
            }
            if (!HasStatus(preflight, "ok"))
            {
                await NotifyBlockedAsync(episode, robotId, battery,
                    ReadMessage(preflight) ?? "Robot preflight failed. Automatic charging did not start.", cancellationToken);
                return;
            }
            var hasActiveWorkflow = preflight.TryGetProperty("checks", out var preflightChecks)
                && preflightChecks.ValueKind == JsonValueKind.Object
                && preflightChecks.TryGetProperty("active_workflow", out var activeWorkflowValue)
                && activeWorkflowValue.ValueKind == JsonValueKind.True;
            var navigationIsInProgress = !string.IsNullOrWhiteSpace(telemetry.ActiveGoalId)
                || telemetry.NavigationState is "SENDING" or "NAVIGATING" or "CANCELING";
            if (navigationIsInProgress && !hasActiveWorkflow)
            {
                await NotifyBlockedAsync(episode, robotId, battery,
                    "A navigation goal is active outside a workflow job. Automatic charging will wait until it finishes.",
                    cancellationToken);
                return;
            }

            if (battery > batteryThreshold)
                return;

            scope.ServiceProvider.GetRequiredService<IdleReturnCoordinator>().CancelIdleReturn(robotId);

            var templateSteps = await db.TaskSteps.AsNoTracking()
                .Where(s => s.WorkflowId == workflow.Id)
                .OrderBy(s => s.SequenceNo)
                .ToListAsync(cancellationToken);
            if (templateSteps.Count == 0)
            {
                await NotifyBlockedAsync(episode, robotId, battery,
                    $"Workflow '{workflow.Name}' has no template steps configured.", cancellationToken);
                return;
            }

            Guid ResolveWorkflowStepId(BuiltWorkflowStep step) =>
                templateSteps.FirstOrDefault(t => string.Equals(t.StepType, step.Type, StringComparison.OrdinalIgnoreCase))?.Id
                ?? templateSteps[0].Id;

            var builtSteps = WorkflowPlanBuilder.BuildChargingPlan(
                new GuidanceTargetEndpoint(
                    charger.Id, charger.Name, charger.PositionX, charger.PositionY, charger.Theta),
                maxSpeed: effectiveParams.MaxLinearSpeed);

            var tasks = builtSteps.Select(step =>
            {
                var workflowStepId = ResolveWorkflowStepId(step);
                return new RobotWorkflowTaskDocument(
                    Guid.NewGuid(),
                    step.Sequence,
                    step.Name,
                    null,
                    [new RobotWorkflowStepDocument(
                        workflowStepId,
                        step.Sequence,
                        step.Type,
                        JsonSerializer.SerializeToElement(step.ToRobotEnvelope()))]);
            }).ToList();

            var code = workflow.Code ?? workflow.Type;
            var document = new RobotWorkflowDocument(1, workflow.Id, workflow.Name, code, tasks);

            var job = new Job(
                "Về điểm sạc (Pin yếu)",
                $"Tự động quay về điểm sạc '{charger.Name}' lúc {GetVietnamNow():dd/MM/yyyy HH:mm:ss} (giờ Việt Nam); pin hiện tại {battery:0.##}% (ngưỡng {batteryThreshold:0.##}%).",
                robotId,
                workflow.Id,
                priority: (int)JobPriority.High,
                mapId: mapId);

            var initialContext = new Dictionary<string, object?>
            {
                ["battery_pct"] = battery,
                ["charger_endpoint_id"] = charger.Id.ToString(),
                ["map_id"] = mapId.ToString()
            };
            await jobData.CreateJobAsync(
                job,
                document,
                JsonSerializer.Serialize(initialContext),
                cancellationToken);
            var storedDocument = await jobData.GetRobotWorkflowDocumentAsync(job.Id, cancellationToken)
                ?? throw new InvalidOperationException("The automatic charging job step configuration was not persisted.");

            var jobTask = await jobData.GetTaskAsync(job.Id, tracking: true, cancellationToken)
                ?? throw new InvalidOperationException("The automatic charging task was not persisted.");
            // Keep the persistent state identical to POST /api/jobs/{id}/start.
            job.Start();
            jobTask.Start();
            jobTask.MarkDispatched();
            jobTask.UpdateExecutionState(JsonSerializer.Serialize(new
            {
                jobId = job.Id,
                robotId,
                status = "ACCEPTED",
                currentStep = (string?)null,
                currentStepType = (string?)null,
                expectedEventType = (string?)null,
                allowedValues = Array.Empty<string>(),
                updatedAt = DateTime.UtcNow
            }));
            await jobData.SaveChangesAsync(cancellationToken);

            JsonElement dispatchResponse;
            try
            {
                using var response = await robotCommands.SendAsync(robotKey, new
                {
                    command = "start_workflow",
                    job_id = job.Id.ToString(),
                    backend_base_url = configuration["LiBot:BackendBaseUrl"]?.TrimEnd('/') ?? string.Empty,
                    steps = storedDocument.Steps
                }, cancellationToken);
                dispatchResponse = response.RootElement.Clone();
            }
            catch (RobotCommandException exception)
            {
                job.Fail();
                jobTask.UpdateExecutionState(JsonSerializer.Serialize(new
                {
                    jobId = job.Id, robotId, status = "FAILED",
                    error = exception.Message, updatedAt = DateTime.UtcNow
                }));
                await jobData.SetJobTaskStatusesAsync(job.Id, "Failed", cancellationToken);
                await jobData.SaveChangesAsync(cancellationToken);
                await NotifyBlockedAsync(episode, robotId, battery, $"Robot rejected automatic charging: {exception.Message}", cancellationToken);
                return;
            }

            if (!HasStatus(dispatchResponse, "accepted"))
            {
                var message = ReadMessage(dispatchResponse) ?? "Robot rejected the automatic charging workflow.";
                job.Fail();
                jobTask.UpdateExecutionState(JsonSerializer.Serialize(new
                {
                    jobId = job.Id, robotId, status = "FAILED",
                    error = message, updatedAt = DateTime.UtcNow
                }));
                await jobData.SetJobTaskStatusesAsync(job.Id, "Failed", cancellationToken);
                await jobData.SaveChangesAsync(cancellationToken);
                await NotifyBlockedAsync(episode, robotId, battery, message, cancellationToken);
                return;
            }

            episode.Triggered = true;
            var queued = dispatchResponse.TryGetProperty("queued", out var queuedValue)
                && queuedValue.ValueKind == JsonValueKind.True;
            await PublishAutoChargeStartedAsync(new
            {
                jobId = job.Id,
                robotId,
                workflowId = workflow.Id,
                batteryPercent = battery,
                chargerEndpointId = charger.Id,
                status = queued ? "QUEUED" : "ACCEPTED",
                queued
            }, cancellationToken);
            await PublishLibrarianNotificationAsync(
                "LOW_BATTERY_RETURN_STARTED",
                robotId,
                $"Robot battery is {battery:0.#}%. It is {(queued ? "finishing its current safe step before returning" : "returning")} to charger '{charger.Name}'.",
                battery,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Automatic low-battery charging dispatch failed.");
            await NotifyBlockedAsync(episode, robotId, battery, "Automatic charging could not be started because of a backend error.", cancellationToken);
        }
        finally
        {
            episode.Gate.Release();
        }
    }

    private async Task NotifyBlockedAsync(
        RuntimeEpisode episode,
        Guid robotId,
        double battery,
        string reason,
        CancellationToken cancellationToken)
    {
        episode.NextAttemptAt = DateTimeOffset.UtcNow.Add(RetryInterval);
        var now = DateTimeOffset.UtcNow;
        if (string.Equals(episode.LastAlertReason, reason, StringComparison.Ordinal)
            && now - episode.LastAlertAt < AlertRepeatInterval)
            return;

        episode.LastAlertReason = reason;
        episode.LastAlertAt = now;
        await PublishLibrarianNotificationAsync(
            "LOW_BATTERY_RETURN_BLOCKED",
            robotId,
            $"Robot battery is {battery:0.#}%, but it will not move to charge: {reason}",
            battery,
            cancellationToken);
    }

    private Task PublishAutoChargeStartedAsync(object payload, CancellationToken cancellationToken) =>
        hub.Clients.Group(RobotHub.LibrarianGroup).SendAsync("AutoChargeStarted", payload, cancellationToken);

    private Task PublishLibrarianNotificationAsync(
        string type,
        Guid robotId,
        string message,
        double battery,
        CancellationToken cancellationToken) =>
        hub.Clients.Group(RobotHub.LibrarianGroup).SendAsync("LibrarianNotification", new
        {
            type,
            robotId,
            batteryPercent = battery,
            message,
            createdAt = DateTime.UtcNow
        }, cancellationToken);

    private static bool HasStatus(JsonElement payload, string expected) =>
        payload.ValueKind == JsonValueKind.Object
        && payload.TryGetProperty("status", out var status)
        && status.ValueKind == JsonValueKind.String
        && string.Equals(status.GetString(), expected, StringComparison.OrdinalIgnoreCase);

    private static string? ReadMessage(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object
        && payload.TryGetProperty("message", out var message)
        && message.ValueKind == JsonValueKind.String
            ? message.GetString()
            : null;

    private static DateTimeOffset GetVietnamNow()
    {
        var timeZoneId = OperatingSystem.IsWindows() ? "SE Asia Standard Time" : "Asia/Ho_Chi_Minh";
        try
        {
            return TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
                TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
        }
        catch (TimeZoneNotFoundException)
        {
            return DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7));
        }
    }

    private sealed class RuntimeEpisode
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public bool Triggered { get; set; }
        public bool ParkedWhileWaitingCharger { get; set; }
        public DateTimeOffset NextAttemptAt { get; set; }
        public DateTimeOffset LastAlertAt { get; set; }
        public string? LastAlertReason { get; set; }
    }
}
