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
    IRobotRuntimeService runtimes,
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
        var isRobotGuid = Guid.TryParse(execution_mode, out _);
        if ((!isRobotGuid && !string.Equals(execution_mode, "real", StringComparison.OrdinalIgnoreCase))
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
        var episodeKey = execution_mode;
        var episode = _episodes.GetOrAdd(episodeKey, _ => new RuntimeEpisode());
        await episode.Gate.WaitAsync(cancellationToken);
        try
        {
            var isRobotGuid = Guid.TryParse(execution_mode, out var parsedRobotId);
            var runtime = isRobotGuid ? null : runtimes.Get("real");
            if (runtime?.Telemetry?.Battery is double latestBattery
                && double.IsFinite(latestBattery)
                && latestBattery is >= 0 and <= 100)
                battery = latestBattery;

            var activeMapText = isRobotGuid ? telemetry.ActiveMapId : runtime?.Telemetry?.ActiveMapId;
            if (!Guid.TryParse(activeMapText, out var mapId))
            {
                await NotifyBlockedAsync(episode, battery, "Robot telemetry does not identify its active map.", cancellationToken);
                return;
            }

            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LiBotDbContext>();
            var workflows = scope.ServiceProvider.GetRequiredService<IWorkflowManagementService>();
            var jobData = scope.ServiceProvider.GetRequiredService<IJobDataRepository>();
            var robotId = isRobotGuid ? (Guid?)parsedRobotId : await jobData.GetRobotIdByMapAsync(mapId, cancellationToken);
            if (robotId is null)
            {
                await NotifyBlockedAsync(episode, battery,
                    "No database robot is assigned to the active map, so the automatic charging job cannot be recorded.",
                    cancellationToken);
                return;
            }

            var robotConfig = await (
                from r in db.Robots.AsNoTracking()
                join m in db.RobotModels.AsNoTracking() on r.ModelId equals m.Id
                where r.Id == robotId.Value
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

            if (!capabilities.HasAutoDock)
            {
                await NotifyBlockedAsync(episode, battery,
                    "Low battery detected, but this robot model does not support auto-docking (has_auto_dock=false).",
                    cancellationToken);
                return;
            }

            var now = DateTimeOffset.UtcNow;
            if (now < episode.NextAttemptAt)
                return;

            var preconditionError = isRobotGuid
                ? (!string.Equals(telemetry.LocalizationState, "LOCALIZED", StringComparison.OrdinalIgnoreCase)
                    ? "Robot must be localized before automatic charging can start."
                    : !telemetry.NavigationReady
                        ? "Nav2 is not ready for automatic charging."
                        : null)
                : GetRuntimePreconditionError(runtime);
            if (preconditionError is not null)
            {
                await NotifyBlockedAsync(episode, battery, preconditionError, cancellationToken);
                return;
            }

            var chargingWorkflowId = await db.Workflows.AsNoTracking()
                .Where(item => item.Code == LiBot.Domain.Workflow.SystemWorkflowCodes.RobotReturnAndCharging && item.Status == WorkflowStatus.Active)
                .Select(item => (Guid?)item.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (chargingWorkflowId is Guid existingWorkflowId)
            {
                var activeJob = await db.Jobs.AsNoTracking()
                    .Where(item => item.RobotId == robotId.Value && item.WorkflowId == existingWorkflowId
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
                            execution_mode = "real",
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
                                execution_mode = "real",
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
                        await NotifyBlockedAsync(episode, battery,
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
                .Take(1)
                .ToListAsync(cancellationToken);
            if (chargers.Count == 0)
            {
                await NotifyBlockedAsync(episode, battery,
                    "The active map has no active CHARGER endpoint. Add one before automatic charging can move the robot.",
                    cancellationToken);
                return;
            }
            var charger = chargers[0];

            // Preempt any non-charging running job on this robot before starting auto-charge.
            var runningNonChargingJobs = await db.Jobs
                .Where(j => j.RobotId == robotId.Value && j.Status == "Running"
                    && (chargingWorkflowId == null || j.WorkflowId != chargingWorkflowId.Value))
                .ToListAsync(cancellationToken);
            foreach (var running in runningNonChargingJobs)
            {
                running.Cancel();
                try
                {
                    await robotCommands.SendAsync(execution_mode, new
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
                    await NotifyBlockedAsync(episode, battery,
                        created.Message ?? "The automatic charging workflow could not be registered.", cancellationToken);
                    return;
                }
                workflow = created.Value;
            }

            JsonElement preflight;
            try
            {
                using var response = await robotCommands.SendAsync(execution_mode, new
                {
                    command = "preflight_workflow",
                    execution_mode = execution_mode,
                    require_hardware = false,
                    allow_active_workflow = true
                }, cancellationToken);
                preflight = response.RootElement.Clone();
            }
            catch (RobotCommandException exception)
            {
                await NotifyBlockedAsync(episode, battery, $"Robot preflight failed: {exception.Message}", cancellationToken);
                return;
            }
            if (!HasStatus(preflight, "ok"))
            {
                await NotifyBlockedAsync(episode, battery,
                    ReadMessage(preflight) ?? "Robot preflight failed. Automatic charging did not start.", cancellationToken);
                return;
            }
            var hasActiveWorkflow = preflight.TryGetProperty("checks", out var preflightChecks)
                && preflightChecks.ValueKind == JsonValueKind.Object
                && preflightChecks.TryGetProperty("active_workflow", out var activeWorkflowValue)
                && activeWorkflowValue.ValueKind == JsonValueKind.True;
            var navigationIsInProgress = runtime?.Telemetry is { } currentTelemetry
                && (!string.IsNullOrWhiteSpace(currentTelemetry.ActiveGoalId)
                    || currentTelemetry.NavigationState is "SENDING" or "NAVIGATING" or "CANCELING");
            if (navigationIsInProgress && !hasActiveWorkflow)
            {
                await NotifyBlockedAsync(episode, battery,
                    "A navigation goal is active outside a workflow job. Automatic charging will wait until it finishes.",
                    cancellationToken);
                return;
            }

            runtime = runtimes.Get("real");
            preconditionError = GetRuntimePreconditionError(runtime);
            if (preconditionError is not null)
            {
                await NotifyBlockedAsync(episode, battery, preconditionError, cancellationToken);
                return;
            }
            if (!isRobotGuid)
            {
                if (!Guid.TryParse(runtime?.Telemetry?.ActiveMapId, out var currentMapId) || currentMapId != mapId)
                {
                    await NotifyBlockedAsync(episode, battery, "The active map changed during preflight. Automatic charging will retry on the current map.", cancellationToken);
                    return;
                }
                battery = runtime!.Telemetry!.Battery!.Value;
            }
            if (battery > batteryThreshold)
                return;

            var documentService = scope.ServiceProvider.GetRequiredService<IWorkflowDocumentService>();
            RobotWorkflowDocument document;
            try
            {
                document = await documentService.BuildRobotDocumentAsync(workflow.Id, cancellationToken)
                    ?? throw new InvalidWorkflowDefinitionException("The automatic charging workflow is unavailable.");
            }
            catch (InvalidWorkflowDefinitionException exception)
            {
                await NotifyBlockedAsync(episode, battery, exception.Message, cancellationToken);
                return;
            }

            var job = new Job(
                "Automatic return to charger",
                $"Tự động quay về điểm sạc '{charger.Name}' lúc {GetVietnamNow():dd/MM/yyyy HH:mm:ss} (giờ Việt Nam); pin hiện tại {battery:0.##}% (ngưỡng {batteryThreshold:0.##}%).",
                robotId.Value,
                workflow.Id,
                priority: (int)JobPriority.High);

            var initialContext = new Dictionary<string, object?>
            {
                ["battery_pct"] = battery,
                ["charging_endpoint"] = new { x = charger.PositionX, y = charger.PositionY, theta = charger.Theta },
                ["charger_endpoint_id"] = charger.Id.ToString(),
                ["active_map_id"] = mapId.ToString(),
                ["job_id"] = job.Id.ToString(),
                ["backend_base_url"] = configuration["LiBot:BackendBaseUrl"]?.TrimEnd('/') ?? string.Empty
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
                execution_mode = "real",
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
                using var response = await robotCommands.SendAsync("real", new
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
                    jobId = job.Id, execution_mode = "real", status = "FAILED",
                    error = exception.Message, updatedAt = DateTime.UtcNow
                }));
                await jobData.SetJobTaskStatusesAsync(job.Id, "Failed", cancellationToken);
                await jobData.SaveChangesAsync(cancellationToken);
                await NotifyBlockedAsync(episode, battery, $"Robot rejected automatic charging: {exception.Message}", cancellationToken);
                return;
            }

            if (!HasStatus(dispatchResponse, "accepted"))
            {
                var message = ReadMessage(dispatchResponse) ?? "Robot rejected the automatic charging workflow.";
                job.Fail();
                jobTask.UpdateExecutionState(JsonSerializer.Serialize(new
                {
                    jobId = job.Id, execution_mode = "real", status = "FAILED",
                    error = message, updatedAt = DateTime.UtcNow
                }));
                await jobData.SetJobTaskStatusesAsync(job.Id, "Failed", cancellationToken);
                await jobData.SaveChangesAsync(cancellationToken);
                await NotifyBlockedAsync(episode, battery, message, cancellationToken);
                return;
            }

            episode.Triggered = true;
            var queued = dispatchResponse.TryGetProperty("queued", out var queuedValue)
                && queuedValue.ValueKind == JsonValueKind.True;
            await PublishAutoChargeStartedAsync(new
            {
                jobId = job.Id,
                execution_mode = "real",
                workflowId = workflow.Id,
                batteryPercent = battery,
                chargerEndpointId = charger.Id,
                status = queued ? "QUEUED" : "ACCEPTED",
                queued
            }, cancellationToken);
            await PublishLibrarianNotificationAsync(
                "LOW_BATTERY_RETURN_STARTED",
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
            await NotifyBlockedAsync(episode, battery, "Automatic charging could not be started because of a backend error.", cancellationToken);
        }
        finally
        {
            episode.Gate.Release();
        }
    }

    private static string? GetRuntimePreconditionError(RobotRuntimeResponse? runtime)
    {
        if (runtime is null || !runtime.Connected || runtime.Stale)
            return "Robot runtime is offline or telemetry is stale. Automatic return is paused for safety.";
        if (runtime.Telemetry?.Battery is not double battery || !double.IsFinite(battery) || battery is < 0 or > 100)
            return "Battery telemetry is missing or invalid. Automatic charging is paused for safety.";
        if (!string.Equals(runtime.Telemetry?.LocalizationState, "LOCALIZED", StringComparison.OrdinalIgnoreCase))
            return "Robot is not localized. Set or restore localization before automatic charging.";
        if (runtime.Telemetry?.NavigationReady != true)
            return "Nav2 is not ready. Automatic charging will retry when navigation is ready.";
        return null;
    }

    private async Task NotifyBlockedAsync(
        RuntimeEpisode episode,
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
            $"Robot battery is {battery:0.#}%, but it will not move to charge: {reason}",
            battery,
            cancellationToken);
    }

    private Task PublishAutoChargeStartedAsync(object payload, CancellationToken cancellationToken) =>
        hub.Clients.Group(RobotHub.LibrarianGroup).SendAsync("AutoChargeStarted", payload, cancellationToken);

    private Task PublishLibrarianNotificationAsync(
        string type,
        string message,
        double battery,
        CancellationToken cancellationToken) =>
        hub.Clients.Group(RobotHub.LibrarianGroup).SendAsync("LibrarianNotification", new
        {
            type,
            execution_mode = "real",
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
        public DateTimeOffset NextAttemptAt { get; set; }
        public DateTimeOffset LastAlertAt { get; set; }
        public string? LastAlertReason { get; set; }
    }
}
