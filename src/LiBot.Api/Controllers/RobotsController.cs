using System.ComponentModel.DataAnnotations;
using LiBot.Api.Authentication;
using LiBot.Api.Filters;
using LiBot.Api.Services;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Robot;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

[ApiController]
[Route("api/robots")]
[Authorize(Policy = AuthPolicies.LibraryManagement)]
[WrapBaseResponse]
public sealed class RobotsController(
    IRobotManagementService service,
    IRobotManagementRepository robotRepository,
    ILibraryMapRepository mapRepository,
    IRobotSessionRegistry sessions,
    IRobotCommandClient commandClient,
    MediaMtxTokenService streamTokens,
    IConfiguration configuration) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<RobotSummaryResponse>>> GetAll(
        [FromQuery] string? provisioningState = null,
        [FromQuery] string? connectionState = null,
        [FromQuery] string? search = null,
        [FromQuery] Guid? activeMapId = null,
        [FromQuery] Guid? floorId = null,
        [FromQuery] string? localizationState = null,
        CancellationToken cancellationToken = default)
    {
        var items = await service.GetAllAsync(
            provisioningState,
            connectionState,
            cancellationToken,
            search,
            activeMapId,
            localizationState);

        if (floorId.HasValue && floorId.Value != Guid.Empty)
        {
            var floorMaps = await mapRepository.GetByFloorAsync(floorId.Value, null, cancellationToken);
            var mapIds = floorMaps.Select(m => m.Id).ToHashSet();
            items = items
                .Where(r =>
                {
                    var mapId = r.ReportedActiveMapId ?? r.DesiredActiveMapId;
                    return mapId.HasValue && mapIds.Contains(mapId.Value);
                })
                .ToArray();
        }

        return Ok(items);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<RobotSummaryResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var robot = await service.GetByIdAsync(id, cancellationToken);
        return robot is null ? NotFound() : Ok(robot);
    }

    [HttpPost]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotProvisioningResponse>> Create(
        [FromBody] CreateRobotRequest request,
        CancellationToken cancellationToken)
    {
        var result = await service.CreateAsync(request, BuildEndpointOptions(), cancellationToken);
        if (!result.IsSuccess || result.Value is null)
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });

        return CreatedAtAction(nameof(GetById), new { id = result.Value.Robot.Id }, result.Value);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotSummaryResponse>> Update(
        Guid id,
        [FromBody] UpdateRobotRequest request,
        CancellationToken cancellationToken) =>
        ToActionResult(await service.UpdateAsync(id, request, cancellationToken));

    [HttpPost("{id:guid}/reissue-credentials")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotProvisioningResponse>> ReissueCredentials(
        Guid id,
        CancellationToken cancellationToken) =>
        ToActionResult(await service.ReissueCredentialsAsync(id, BuildEndpointOptions(), cancellationToken));

    [HttpPost("{id:guid}/factory-reset")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotProvisioningResponse>> FactoryReset(
        Guid id,
        CancellationToken cancellationToken) =>
        ToActionResult(await service.FactoryResetAsync(id, BuildEndpointOptions(), cancellationToken));

    [HttpPost("{id:guid}/decommission")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<RobotSummaryResponse>> Decommission(
        Guid id,
        CancellationToken cancellationToken) =>
        ToActionResult(await service.DecommissionAsync(id, cancellationToken));

    public sealed record ActivateMapRequest(Guid MapId);

    [HttpPut("{id:guid}/active-map")]
    public async Task<IActionResult> SetActiveMap(
        Guid id,
        [FromBody] ActivateMapRequest request,
        CancellationToken cancellationToken)
    {
        var robot = await robotRepository.GetRobotByIdAsync(id, tracking: true, cancellationToken);
        if (robot is null)
            return NotFound(new { message = "Robot not found." });
        if (robot.ProvisioningState != RobotProvisioningStates.Active)
            return Conflict(new { message = "Robot must be ACTIVE before activating a map." });

        var session = sessions.Get(id);
        if (session is null || session.ConnectionState != RobotConnectionStates.Online)
            return Conflict(new { message = "Robot must be ONLINE to activate a map." });

        if (await robotRepository.HasRunningJobAsync(id, cancellationToken))
            return Conflict(new { message = "Cannot switch active map while a job is Running." });

        var map = await mapRepository.GetByIdAsync(request.MapId, tracking: false, cancellationToken);
        if (map is null)
            return NotFound(new { message = "Map not found." });
        if (map.Status != MapStatus.READY)
            return Conflict(new { message = "Only READY maps can be activated." });

        var readiness = await mapRepository.GetReadinessSummaryAsync(map.Id, map.FloorId, cancellationToken);
        if (readiness.ChargerCount == 0 || readiness.ParkCount == 0)
        {
            return Conflict(new
            {
                message = "Map must have at least 1 active CHARGER endpoint and 1 active PARK endpoint before activation.",
                chargerCount = readiness.ChargerCount,
                parkCount = readiness.ParkCount
            });
        }

        robot.SetDesiredActiveMap(map.Id);
        await robotRepository.SaveChangesAsync(cancellationToken);

        var assignedCount = readiness.AssignedRobotsCount;
        var totalFloorShelves = readiness.Shelves.Count;
        var anchoredCount = readiness.Shelves.Count(s => s.Anchored);

        var desiredMapConfig = await robotRepository.GetDesiredMapConfigAsync(map.Id, cancellationToken);
        await commandClient.PublishCommandAsync(
            robot.Id,
            "activate_map",
            desiredMapConfig,
            60,
            cancellationToken);

        var warnings = new List<string>();
        if (assignedCount > readiness.ParkCount)
            warnings.Add($"Assigned robots ({assignedCount}) exceed PARK endpoints ({readiness.ParkCount}).");
        if (anchoredCount < totalFloorShelves)
            warnings.Add($"{totalFloorShelves - anchoredCount} shelf(s) on this floor do not have SHELF_ANCHOR on this map.");

        return Ok(new
        {
            robotId = robot.Id,
            desiredActiveMapId = map.Id,
            warnings
        });
    }

    public sealed record MappingControlRequest(Guid MapId);

    [HttpPost("{id:guid}/mapping/start")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<IActionResult> StartMapping(
        Guid id,
        [FromBody] MappingControlRequest request,
        CancellationToken cancellationToken)
    {
        var robot = await robotRepository.GetRobotByIdAsync(id, tracking: false, cancellationToken);
        if (robot is null) return NotFound(new { message = "Robot not found." });
        if (robot.ProvisioningState != RobotProvisioningStates.Active)
            return Conflict(new { message = "Robot must be ACTIVE to start mapping." });

        var session = sessions.Get(id);
        if (session is null || session.ConnectionState != RobotConnectionStates.Online)
            return Conflict(new { message = "Robot must be ONLINE to start mapping." });

        var hasRunningJob = await robotRepository.HasRunningJobAsync(id, cancellationToken);
        if (hasRunningJob)
            return Conflict(new { message = "Cannot start mapping while a job is Running." });

        var map = await mapRepository.GetByIdAsync(request.MapId, tracking: false, cancellationToken);
        if (map is null) return NotFound(new { message = "Draft map not found." });
        if (map.Status != MapStatus.DRAFT)
            return Conflict(new { message = "Only DRAFT maps can be scanned with SLAM." });

        await commandClient.PublishCommandAsync(id, "start_mapping", new { map_id = map.Id }, 30, cancellationToken);
        return Accepted(new { robotId = id, mapId = map.Id });
    }

    [HttpPost("{id:guid}/mapping/finish")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<IActionResult> FinishMapping(
        Guid id,
        [FromBody] MappingControlRequest request,
        CancellationToken cancellationToken)
    {
        var session = sessions.Get(id);
        if (session is null || session.ConnectionState != RobotConnectionStates.Online)
            return Conflict(new { message = "Robot must be ONLINE to finish mapping." });

        await commandClient.PublishCommandAsync(id, "finish_mapping", new { map_id = request.MapId }, 60, cancellationToken);
        return Accepted(new { robotId = id, mapId = request.MapId });
    }

    [HttpPost("{id:guid}/mapping/stop")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<IActionResult> StopMapping(
        Guid id,
        CancellationToken cancellationToken)
    {
        var session = sessions.Get(id);
        if (session is null || session.ConnectionState != RobotConnectionStates.Online)
            return Conflict(new { message = "Robot must be ONLINE to stop mapping." });

        await commandClient.PublishCommandAsync(id, "stop_mapping", new { }, 30, cancellationToken);
        return Accepted(new { robotId = id });
    }

    public sealed record RobotInitialPoseRequest(
        [Range(-1000, 1000)] double X,
        [Range(-1000, 1000)] double Y,
        [Range(-100, 100)] double Yaw);

    public sealed record RobotNavigationGoalRequest(
        [Range(-1000, 1000)] double X,
        [Range(-1000, 1000)] double Y,
        [Range(-100, 100)] double Yaw,
        string SpeedMode = "NORMAL",
        string ObstaclePolicy = "REROUTE",
        [Range(1, 600)] int TimeoutSec = 180);

    [HttpPost("{id:guid}/initial-pose")]
    public async Task<IActionResult> SetInitialPose(
        Guid id,
        [FromBody] RobotInitialPoseRequest request,
        CancellationToken cancellationToken)
    {
        var (_, error) = await RequireOnlineRobotAsync(id, requireActive: true, cancellationToken);
        if (error is not null) return error;

        await commandClient.PublishCommandAsync(
            id,
            "set_initial_pose",
            new { pose = new { x = request.X, y = request.Y, yaw = request.Yaw } },
            15,
            cancellationToken);

        return Accepted(new { robotId = id, x = request.X, y = request.Y, yaw = request.Yaw });
    }

    [HttpPost("{id:guid}/manual-stop")]
    public async Task<IActionResult> ManualStop(
        Guid id,
        CancellationToken cancellationToken,
        [FromQuery] bool resumeNavigation = false)
    {
        var (_, error) = await RequireOnlineRobotAsync(id, requireActive: false, cancellationToken);
        if (error is not null) return error;

        await commandClient.PublishCommandAsync(
            id,
            "manual_stop",
            new { resume_navigation = resumeNavigation },
            5,
            cancellationToken);

        return Accepted(new { robotId = id, resumeNavigation });
    }

    [HttpPost("{id:guid}/navigation-goals")]
    public async Task<IActionResult> Navigate(
        Guid id,
        [FromBody] RobotNavigationGoalRequest request,
        CancellationToken cancellationToken)
    {
        var (session, error) = await RequireOnlineRobotAsync(id, requireActive: true, cancellationToken);
        if (error is not null) return error;

        if (!string.Equals(session!.LocalizationState, RobotLocalizationStates.Localized, StringComparison.OrdinalIgnoreCase)
            || !session.NavigationReady)
        {
            return Conflict(new { message = "Robot must be LOCALIZED and navigation-ready before starting navigation." });
        }

        var commandId = Guid.NewGuid().ToString("N");
        await commandClient.PublishCommandAsync(
            id,
            "start_navigation",
            new
            {
                command_id = commandId,
                target = new { x = request.X, y = request.Y, theta = request.Yaw },
                speed_mode = request.SpeedMode,
                obstacle_policy = request.ObstaclePolicy,
                timeout_sec = request.TimeoutSec,
            },
            15,
            cancellationToken);

        return Accepted(new NavigationGoalResponse(commandId, "ACCEPTED"));
    }

    [HttpDelete("{id:guid}/navigation-goals/{commandId}")]
    public async Task<IActionResult> CancelNavigation(
        Guid id,
        string commandId,
        CancellationToken cancellationToken)
    {
        var (_, error) = await RequireOnlineRobotAsync(id, requireActive: false, cancellationToken);
        if (error is not null) return error;

        await commandClient.PublishCommandAsync(
            id,
            "cancel_navigation",
            new { command_id = commandId },
            10,
            cancellationToken);

        return Accepted(new { robotId = id, commandId });
    }

    private async Task<(RobotSessionSnapshot? Session, IActionResult? Error)> RequireOnlineRobotAsync(
        Guid id,
        bool requireActive,
        CancellationToken cancellationToken)
    {
        var robot = await robotRepository.GetRobotByIdAsync(id, tracking: false, cancellationToken);
        if (robot is null) return (null, NotFound(new { message = "Robot not found." }));
        if (requireActive && robot.ProvisioningState != RobotProvisioningStates.Active)
            return (null, Conflict(new { message = "Robot must be ACTIVE." }));

        var session = sessions.Get(id);
        if (session is null || session.ConnectionState != RobotConnectionStates.Online)
            return (null, Conflict(new { message = "Robot must be ONLINE." }));

        return (session, null);
    }

    [HttpPost("{id:guid}/stream-token")]
    public async Task<IActionResult> IssueStreamToken(Guid id, CancellationToken cancellationToken)
    {
        var (_, error) = await RequireOnlineRobotAsync(id, requireActive: false, cancellationToken);
        if (error is not null) return error;

        try
        {
            using var response = await commandClient.SendAsync(id.ToString("D"), new
            {
                command = "start_camera_stream",
                fps = 15
            }, cancellationToken);
            if (response.RootElement.TryGetProperty("status", out var statusProp)
                && string.Equals(statusProp.GetString(), "error", StringComparison.OrdinalIgnoreCase))
            {
                var msg = response.RootElement.TryGetProperty("message", out var msgProp)
                    ? msgProp.GetString()
                    : "Robot could not start camera stream.";
                return Conflict(new { message = msg });
            }
        }
        catch (RobotCommandException exception)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = exception.Message });
        }

        var (token, expiresAtUtc) = streamTokens.IssueToken(id);
        var whepBaseUrl = configuration["MediaMtx:PublicWhepBaseUrl"] ?? "/mediamtx";
        return Ok(new
        {
            robotId = id,
            streamToken = token,
            expiresAtUtc,
            whepUrl = $"{whepBaseUrl.TrimEnd('/')}/robots/{id:D}/whep?token={token}",
            streaming = true
        });
    }

    [HttpPost("{id:guid}/stream-stop")]
    public async Task<IActionResult> StopStream(Guid id, CancellationToken cancellationToken)
    {
        var session = sessions.Get(id);
        if (session is not null && session.ConnectionState == RobotConnectionStates.Online)
        {
            try
            {
                await commandClient.SendAsync(id.ToString("D"), new
                {
                    command = "stop_camera_stream"
                }, cancellationToken);
            }
            catch (RobotCommandException)
            {
                // Best-effort stop on viewer disconnect
            }
        }

        return Ok(new { robotId = id, streaming = false });
    }

    [HttpPost("{id:guid}/camera/inspect-shelf")]
    [SkipBaseResponse]
    public async Task<IActionResult> InspectShelf(
        Guid id,
        CancellationToken cancellationToken,
        [FromQuery] bool withOverlay = true)
    {
        var (_, error) = await RequireOnlineRobotAsync(id, requireActive: false, cancellationToken);
        if (error is not null) return error;

        try
        {
            using var response = await commandClient.SendAsync(id.ToString("D"), new
            {
                command = "inspect_shelf",
                with_overlay = withOverlay
            }, cancellationToken);
            return Content(response.RootElement.GetRawText(), "application/json");
        }
        catch (RobotCommandException exception)
        {
            return StatusCode(502, new { message = exception.Message });
        }
    }

    private DeviceJsonEndpointOptions BuildEndpointOptions()
    {
        var brokerHost = configuration["RobotMqtt:PublicHost"]
            ?? configuration["RobotMqtt:Host"]
            ?? "localhost";
        var brokerPort = configuration.GetValue<int?>("RobotMqtt:PublicPort")
            ?? configuration.GetValue<int?>("RobotMqtt:Port")
            ?? 1883;
        var brokerUseTls = configuration.GetValue<bool?>("RobotMqtt:PublicUseTls")
            ?? configuration.GetValue<bool?>("RobotMqtt:UseTls")
            ?? false;
        var apiBaseUrl = configuration["LiBot:BackendBaseUrl"];
        if (string.IsNullOrWhiteSpace(apiBaseUrl))
            apiBaseUrl = Request?.Host.HasValue == true
                ? $"{Request.Scheme}://{Request.Host.Value}"
                : "http://localhost:5205";

        return new DeviceJsonEndpointOptions(brokerHost, brokerPort, brokerUseTls, apiBaseUrl);
    }

    private ActionResult<T> ToActionResult<T>(RobotOperationResult<T> result)
    {
        if (result.IsSuccess && result.Value is not null)
            return Ok(result.Value);
        if (result.StatusCode == 404)
            return NotFound();
        return StatusCode(result.StatusCode, new { message = result.ErrorMessage });
    }
}
