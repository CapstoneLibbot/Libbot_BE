using System.Text.Json;
using LiBot.Api.Authentication;
using LiBot.Api.Filters;
using LiBot.Api.Services;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Workflow;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Domain.Workflow;
using LiBot.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Api.Controllers;

/// <summary>Typed 1-step job dispatch endpoints for Inventory, Patrol, Charging, and General workflows.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
[WrapBaseResponse]
public sealed class TypedWorkflowJobsController(
    LiBotDbContext db,
    IJobDataService jobData,
    IInventoryWorkflowRepository inventoryRepository,
    IWorkflowDataService workflowData,
    IRobotSessionRegistry sessions,
    RobotWorkflowDispatcher workflowDispatcher,
    IdleReturnCoordinator idleReturn) : ControllerBase
{
    [HttpPost("api/inventory/jobs")]
    public async Task<IActionResult> StartInventoryJob(
        [FromBody] StartInventoryJobRequest request,
        CancellationToken cancellationToken)
    {
        if (request.RobotId == Guid.Empty || request.MapId == Guid.Empty || request.ShelfIds is not { Length: > 0 })
            return BadRequest(new { message = "robotId, mapId and at least one shelfId are required." });

        var validation = await ValidateRobotReadyAsync(request.RobotId, request.MapId, cancellationToken);
        if (validation.ErrorResult is not null) return validation.ErrorResult;

        var workflow = await db.Workflows.AsNoTracking()
            .FirstOrDefaultAsync(w => w.Code == SystemWorkflowCodes.BookshelfInventory && w.Status == WorkflowStatus.Active, cancellationToken);
        if (workflow is null)
            return Conflict(new { message = "Active BOOKSHELF_INVENTORY workflow was not found." });

        var shelfIds = request.ShelfIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        var shelves = await db.Shelves.AsNoTracking()
            .Where(s => shelfIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, cancellationToken);
        var anchors = await (
            from a in db.ShelfAnchors.AsNoTracking()
            join se in db.Endpoints.AsNoTracking() on a.StartEndpointId equals se.Id
            where se.MapId == request.MapId && shelfIds.Contains(a.ShelfId)
            select a
        ).ToDictionaryAsync(a => a.ShelfId, cancellationToken);
        var levelsByShelf = await db.ShelfLevels.AsNoTracking()
            .Where(l => shelfIds.Contains(l.ShelfId))
            .GroupBy(l => l.ShelfId)
            .ToDictionaryAsync(g => g.Key, g => g.Count(), cancellationToken);

        var endpointIds = anchors.Values.SelectMany(a => new[] { a.StartEndpointId, a.EndEndpointId }).Distinct().ToArray();
        var endpoints = await db.Endpoints.AsNoTracking()
            .Where(e => e.IsActive && e.MapId == request.MapId && endpointIds.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, cancellationToken);

        var effectiveParams = validation.Session?.EffectiveParams;
        var clearance = effectiveParams?.ShelfClearanceM ?? 0.75;
        var confThreshold = effectiveParams?.BookDetectConfThreshold ?? 0.50;

        var planInputs = new List<InventoryShelfPlanInput>(shelfIds.Length);
        foreach (var shelfId in shelfIds)
        {
            if (!shelves.TryGetValue(shelfId, out var shelf))
                return NotFound(new { message = $"Shelf '{shelfId}' was not found." });
            if (!anchors.TryGetValue(shelfId, out var anchor)
                || !endpoints.TryGetValue(anchor.StartEndpointId, out var startEp)
                || !endpoints.TryGetValue(anchor.EndEndpointId, out var endEp))
            {
                return Conflict(new { message = $"Shelf '{shelf.Name}' has no valid SHELF_ANCHOR on the active map." });
            }

            var expectedLevels = levelsByShelf.GetValueOrDefault(shelfId, 2);
            planInputs.Add(new InventoryShelfPlanInput(
                shelfId,
                shelf.Name,
                new GuidanceTargetEndpoint(startEp.Id, startEp.Name, startEp.PositionX, startEp.PositionY, startEp.Theta),
                new GuidanceTargetEndpoint(endEp.Id, endEp.Name, endEp.PositionX, endEp.PositionY, endEp.Theta),
                Math.Max(1, expectedLevels),
                clearance,
                confThreshold));
        }

        var builtSteps = WorkflowPlanBuilder.BuildInventoryPlan(planInputs);
        var jobName = string.IsNullOrWhiteSpace(request.Name)
            ? $"Kiểm kê {planInputs.Count} kệ - {DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)):dd/MM HH:mm}"
            : request.Name.Trim();
        var scopeSnapshot = JsonSerializer.Serialize(new
        {
            map_id = request.MapId,
            target_shelves = shelfIds
        });

        return await CreateAndDispatchAsync(
            request.RobotId,
            request.MapId,
            workflow,
            jobName,
            request.Description,
            scopeSnapshot,
            builtSteps,
            beforeDispatch: async (jobId, ct) =>
            {
                var scopeJson = JsonSerializer.SerializeToElement(planInputs.Select(s => new
                {
                    shelf_id = s.ShelfId,
                    shelf_code = s.ShelfCode,
                    expected_levels = s.ExpectedLevels
                }));
                await inventoryRepository.InitializeReportAsync(jobId, scopeJson, ct);
            },
            cancellationToken);
    }

    [HttpPost("api/patrol/jobs")]
    public async Task<IActionResult> StartPatrolJob(
        [FromBody] StartPatrolJobRequest request,
        CancellationToken cancellationToken)
    {
        if (request.RobotId == Guid.Empty || request.MapId == Guid.Empty || request.EndpointIds is not { Length: > 0 })
            return BadRequest(new { message = "robotId, mapId and at least one endpointId are required." });

        var validation = await ValidateRobotReadyAsync(request.RobotId, request.MapId, cancellationToken);
        if (validation.ErrorResult is not null) return validation.ErrorResult;

        var workflow = await db.Workflows.AsNoTracking()
            .FirstOrDefaultAsync(w => w.Code == SystemWorkflowCodes.LibraryPatrol && w.Status == WorkflowStatus.Active, cancellationToken);
        if (workflow is null)
            return Conflict(new { message = "Active LIBRARY_PATROL workflow was not found." });

        var endpointIds = request.EndpointIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        var endpoints = await db.Endpoints.AsNoTracking()
            .Where(e => e.IsActive && e.MapId == request.MapId && endpointIds.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, cancellationToken);

        var points = new List<PatrolPointPlanInput>(endpointIds.Length);
        foreach (var epId in endpointIds)
        {
            if (!endpoints.TryGetValue(epId, out var ep))
                return Conflict(new { message = $"Endpoint '{epId}' is not active on the selected map." });
            points.Add(new PatrolPointPlanInput(ep.Id, ep.Name, ep.PositionX, ep.PositionY, ep.Theta));
        }

        var mapName = await db.Maps.AsNoTracking()
            .Where(m => m.Id == request.MapId)
            .Select(m => m.Name)
            .FirstOrDefaultAsync(cancellationToken) ?? "Map";
        var jobName = string.IsNullOrWhiteSpace(request.Name)
            ? $"Tuần tra {mapName} - {DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)):dd/MM HH:mm}"
            : request.Name.Trim();

        var builtSteps = WorkflowPlanBuilder.BuildPatrolPlan(points);
        var scopeSnapshot = JsonSerializer.Serialize(new
        {
            map_id = request.MapId,
            target_endpoints = endpointIds
        });

        return await CreateAndDispatchAsync(
            request.RobotId,
            request.MapId,
            workflow,
            jobName,
            request.Description,
            scopeSnapshot,
            builtSteps,
            beforeDispatch: (jobId, ct) => workflowData.InitializePatrolReportAsync(jobId, jobName, points, ct),
            cancellationToken);
    }

    [HttpPost("api/charging/jobs")]
    public async Task<IActionResult> StartChargingJob(
        [FromBody] StartChargingJobRequest request,
        CancellationToken cancellationToken)
    {
        if (request.RobotId == Guid.Empty || request.MapId == Guid.Empty)
            return BadRequest(new { message = "robotId and mapId are required." });

        var validation = await ValidateRobotReadyAsync(request.RobotId, request.MapId, cancellationToken);
        if (validation.ErrorResult is not null) return validation.ErrorResult;

        var workflow = await db.Workflows.AsNoTracking()
            .FirstOrDefaultAsync(w => w.Code == SystemWorkflowCodes.RobotReturnAndCharging && w.Status == WorkflowStatus.Active, cancellationToken);
        if (workflow is null)
            return Conflict(new { message = "Active ROBOT_RETURN_AND_CHARGING workflow was not found." });

        var chargerId = await idleReturn.TryAcquireChargerOrQueueAsync(request.RobotId, request.MapId, cancellationToken);
        if (chargerId is null)
            return Conflict(new { message = "All CHARGER endpoints are currently occupied. Robot queued at a free PARK point." });

        var charger = await db.Endpoints.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == chargerId.Value && e.IsActive, cancellationToken);
        if (charger is null)
            return Conflict(new { message = "Assigned CHARGER endpoint was not found." });

        var builtSteps = WorkflowPlanBuilder.BuildChargingPlan(
            new GuidanceTargetEndpoint(charger.Id, charger.Name, charger.PositionX, charger.PositionY, charger.Theta));
        var scopeSnapshot = JsonSerializer.Serialize(new
        {
            map_id = request.MapId,
            charger_endpoint_id = charger.Id
        });

        return await CreateAndDispatchAsync(
            request.RobotId,
            request.MapId,
            workflow,
            "Về điểm sạc",
            null,
            scopeSnapshot,
            builtSteps,
            beforeDispatch: null,
            cancellationToken);
    }

    [HttpPost("api/jobs/general")]
    public async Task<IActionResult> StartGeneralJob(
        [FromBody] StartGeneralJobRequest request,
        CancellationToken cancellationToken)
    {
        if (request.WorkflowId == Guid.Empty || request.RobotId == Guid.Empty || request.MapId == Guid.Empty)
            return BadRequest(new { message = "workflowId, robotId and mapId are required." });

        var validation = await ValidateRobotReadyAsync(request.RobotId, request.MapId, cancellationToken);
        if (validation.ErrorResult is not null) return validation.ErrorResult;

        var workflow = await db.Workflows.AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == request.WorkflowId && w.Status == WorkflowStatus.Active, cancellationToken);
        if (workflow is null)
            return NotFound(new { message = "Active workflow was not found." });

        var templateSteps = await jobData.GetWorkflowStepsAsync(workflow.Id, cancellationToken);
        if (templateSteps.Count == 0)
            return BadRequest(new { message = "Workflow has no steps configured." });

        var requestedEndpointIds = (request.StepOverrides ?? [])
            .Where(o => o.EndpointId.HasValue && o.EndpointId.Value != Guid.Empty)
            .Select(o => o.EndpointId!.Value)
            .Distinct()
            .ToArray();

        var endpoints = requestedEndpointIds.Length == 0
            ? new Dictionary<Guid, Domain.Library.Endpoint>()
            : await db.Endpoints.AsNoTracking()
                .Where(e => e.IsActive && e.MapId == request.MapId && requestedEndpointIds.Contains(e.Id))
                .ToDictionaryAsync(e => e.Id, cancellationToken);

        var definitions = templateSteps
            .Select(s => new GeneralStepDefinition(s.Sequence, s.Type, s.Name, s.Configuration ?? default))
            .ToList();

        var overrides = new List<GeneralStepOverride>();
        foreach (var ov in request.StepOverrides ?? [])
        {
            GuidanceTargetEndpoint? target = null;
            if (ov.EndpointId is Guid epId && epId != Guid.Empty)
            {
                if (!endpoints.TryGetValue(epId, out var ep))
                    return Conflict(new { message = $"Endpoint '{epId}' is not active on the selected map." });
                target = new GuidanceTargetEndpoint(ep.Id, ep.Name, ep.PositionX, ep.PositionY, ep.Theta);
            }
            overrides.Add(new GeneralStepOverride(ov.Sequence, target, ov.MaxSpeed, ov.DurationSec, ov.Channel, ov.Content));
        }

        IReadOnlyList<BuiltWorkflowStep> builtSteps;
        try
        {
            builtSteps = WorkflowPlanBuilder.BuildGeneralPlan(definitions, overrides);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }

        var jobName = string.IsNullOrWhiteSpace(request.Name) ? workflow.Name : request.Name.Trim();
        var scopeSnapshot = JsonSerializer.Serialize(new
        {
            map_id = request.MapId,
            workflow_id = request.WorkflowId,
            step_overrides = request.StepOverrides
        });

        return await CreateAndDispatchAsync(
            request.RobotId,
            request.MapId,
            workflow,
            jobName,
            request.Description,
            scopeSnapshot,
            builtSteps,
            beforeDispatch: null,
            cancellationToken);
    }

    private async Task<(IActionResult? ErrorResult, RobotSessionSnapshot? Session)> ValidateRobotReadyAsync(
        Guid robotId,
        Guid mapId,
        CancellationToken cancellationToken)
    {
        var robot = await db.Robots.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == robotId, cancellationToken);
        if (robot is null)
            return (NotFound(new { message = "Robot not found." }), null);
        if (!string.Equals(robot.ProvisioningState, "ACTIVE", StringComparison.OrdinalIgnoreCase))
            return (Conflict(new { message = "Robot must be ACTIVE before receiving a job." }), null);

        var session = sessions.Get(robotId);
        var conn = session?.ConnectionState ?? robot.ConnectionState;
        var loc = session?.LocalizationState ?? robot.LocalizationState;
        var activeMap = session?.ReportedActiveMapId ?? robot.ReportedActiveMapId;

        if (!string.Equals(conn, "ONLINE", StringComparison.OrdinalIgnoreCase))
            return (Conflict(new { message = "Robot must be ONLINE." }), session);
        if (!string.Equals(loc, "LOCALIZED", StringComparison.OrdinalIgnoreCase))
            return (Conflict(new { message = "Robot must be LOCALIZED." }), session);
        if (activeMap != mapId)
            return (Conflict(new { message = "Robot active map does not match the requested mapId." }), session);

        var activeJob = await jobData.GetActiveJobForRobotAsync(robotId, Guid.Empty, cancellationToken);
        if (activeJob is not null)
            return (Conflict(new { message = "Robot already has an active running job." }), session);

        return (null, session);
    }

    private async Task<IActionResult> CreateAndDispatchAsync(
        Guid robotId,
        Guid mapId,
        WorkflowDefinition workflow,
        string jobName,
        string? description,
        string scopeSnapshot,
        IReadOnlyList<BuiltWorkflowStep> builtSteps,
        Func<Guid, CancellationToken, Task>? beforeDispatch,
        CancellationToken cancellationToken)
    {
        idleReturn.CancelIdleReturn(robotId);

        var templateSteps = await db.TaskSteps.AsNoTracking()
            .Where(s => s.WorkflowId == workflow.Id)
            .OrderBy(s => s.SequenceNo)
            .ToListAsync(cancellationToken);
        if (templateSteps.Count == 0)
            return Conflict(new { message = $"Workflow '{workflow.Name}' has no template steps configured." });

        Guid ResolveWorkflowStepId(BuiltWorkflowStep step) =>
            templateSteps.FirstOrDefault(t => string.Equals(t.StepType, step.Type, StringComparison.OrdinalIgnoreCase))?.Id
            ?? templateSteps[0].Id;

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
        var job = new Job(jobName, string.IsNullOrWhiteSpace(description) ? workflow.Description : description.Trim(),
            robotId, workflow.Id, priority: (int)JobPriority.Normal, mapId: mapId);

        await jobData.CreateJobAsync(job, document, scopeSnapshot, cancellationToken);
        if (beforeDispatch is not null)
            await beforeDispatch(job.Id, cancellationToken);

        var robotIdStr = robotId.ToString("D");
        var preflight = await workflowDispatcher.PreflightAsync(robotIdStr, document, cancellationToken);
        if (!preflight.Ok)
        {
            job.Fail();
            await jobData.SetJobTaskStatusesAsync(job.Id, "Failed", cancellationToken);
            await jobData.SaveChangesAsync(cancellationToken);
            return Conflict(new { jobId = job.Id, status = "FAILED", message = preflight.ErrorMessage });
        }

        var task = await jobData.GetTaskAsync(job.Id, tracking: true, cancellationToken);
        job.Start();
        task?.Start();
        task?.MarkDispatched();
        await jobData.SaveChangesAsync(cancellationToken);

        var dispatch = await workflowDispatcher.StartWorkflowAsync(robotIdStr, job.Id, document, null, cancellationToken);
        if (!dispatch.Ok)
        {
            job.Fail();
            await jobData.SetJobTaskStatusesAsync(job.Id, "Failed", cancellationToken);
            await jobData.SaveChangesAsync(cancellationToken);
            return Conflict(new { jobId = job.Id, status = "FAILED", message = dispatch.ErrorMessage });
        }

        return Ok(new { jobId = job.Id, name = job.Name, status = "RUNNING", stepCount = builtSteps.Count });
    }
}

public sealed record StartInventoryJobRequest(
    Guid RobotId,
    Guid MapId,
    Guid[] ShelfIds,
    string? Name = null,
    string? Description = null);

public sealed record StartPatrolJobRequest(
    Guid RobotId,
    Guid MapId,
    Guid[] EndpointIds,
    string? Name = null,
    string? Description = null);

public sealed record StartChargingJobRequest(
    Guid RobotId,
    Guid MapId);

public sealed record GeneralStepOverrideDto(
    int Sequence,
    Guid? EndpointId = null,
    double? MaxSpeed = null,
    double? DurationSec = null,
    string? Channel = null,
    string? Content = null);

public sealed record StartGeneralJobRequest(
    Guid WorkflowId,
    Guid RobotId,
    Guid MapId,
    string? Name = null,
    string? Description = null,
    GeneralStepOverrideDto[]? StepOverrides = null);
