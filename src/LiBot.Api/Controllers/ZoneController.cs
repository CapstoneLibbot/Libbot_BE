using LiBot.Api.Authentication;
using LiBot.Api.Filters;
using LiBot.Api.Services;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services.Robot;
using LiBot.Domain.Library;
using LiBot.Domain.Robot;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

/// <summary>CRUD zones, recompute MAP.zones_checksum, and push updates to all ONLINE robots on the map.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.LibraryManagement)]
[Route("api/zones")]
[WrapBaseResponse]
public sealed class ZoneController(
    ILibraryResourceService<Zone, ZoneDto> service,
    ILibraryMapService maps,
    IZoneRepository zoneRepository,
    IRobotSessionRegistry sessions,
    IRobotCommandClient commandClient,
    ILogger<ZoneController> logger) : LibraryResourceController<Zone, ZoneDto>(service)
{
    [HttpPost]
    public override async Task<IActionResult> Create(ZoneDto dto, CancellationToken cancellationToken)
    {
        if (!TryValidateZone(dto, out var validationError))
            return BadRequest(new { message = validationError });

        var map = await maps.GetByIdAsync(dto.MapId, cancellationToken);
        if (map is null)
            return NotFound(new { message = "Map was not found." });
        if (!MapBoundsValidator.Contains(map, dto.MinX, dto.MinY, dto.MaxX, dto.MaxY))
            return BadRequest(new { message = "Zone bounds must be inside the selected map bounds." });

        var result = await base.Create(dto, cancellationToken);
        if (result is ObjectResult { StatusCode: StatusCodes.Status201Created })
            await RefreshActiveRuntimeZones(dto.MapId, cancellationToken);
        return result;
    }

    [HttpPut("{id:guid}")]
    public override async Task<IActionResult> Update(Guid id, ZoneDto dto, CancellationToken cancellationToken)
    {
        if (!TryValidateZone(dto, out var validationError))
            return BadRequest(new { message = validationError });

        var map = await maps.GetByIdAsync(dto.MapId, cancellationToken);
        if (map is null)
            return NotFound(new { message = "Map was not found." });
        if (!MapBoundsValidator.Contains(map, dto.MinX, dto.MinY, dto.MaxX, dto.MaxY))
            return BadRequest(new { message = "Zone bounds must be inside the selected map bounds." });

        var previous = await ResourceService.GetByIdAsync(id, cancellationToken);
        var result = await base.Update(id, dto, cancellationToken);
        if (result is OkObjectResult)
        {
            if (previous is not null && previous.MapId != dto.MapId)
                await RefreshActiveRuntimeZones(previous.MapId, cancellationToken);
            await RefreshActiveRuntimeZones(dto.MapId, cancellationToken);
        }
        return result;
    }

    [HttpDelete("{id:guid}")]
    public override async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var previous = await ResourceService.GetByIdAsync(id, cancellationToken);
        var result = await base.Delete(id, cancellationToken);
        if (result is NoContentResult && previous is not null)
            await RefreshActiveRuntimeZones(previous.MapId, cancellationToken);
        return result;
    }

    private static bool TryValidateZone(ZoneDto dto, out string? error)
    {
        try
        {
            _ = dto.ToEntity();
            error = null;
            return true;
        }
        catch (ArgumentException exception)
        {
            error = exception.Message;
            return false;
        }
    }

    private async Task RefreshActiveRuntimeZones(Guid mapId, CancellationToken cancellationToken)
    {
        var zonesChecksum = await maps.RecomputeZonesChecksumAsync(mapId, cancellationToken);
        var activeZones = (await ResourceService.GetAllAsync(cancellationToken))
            .Where(zone => zone.MapId == mapId && zone.IsActive)
            .Select(zone => new DeviceZoneConfig(
                zone.Id,
                zone.Name,
                zone.ZoneType,
                zone.MaxSpeed,
                zone.MinX,
                zone.MinY,
                zone.MaxX,
                zone.MaxY))
            .ToList();

        var onlineRobotsOnMap = await zoneRepository.GetActiveRobotIdsOnMapAsync(mapId, cancellationToken);

        foreach (var robotId in onlineRobotsOnMap)
        {
            var session = sessions.Get(robotId);
            if (session is null || session.ConnectionState != RobotConnectionStates.Online)
                continue;

            try
            {
                using var response = await commandClient.SendAsync(
                    robotId.ToString("D"),
                    new
                    {
                        command = "update_navigation_zones",
                        map_id = mapId,
                        zones_checksum = zonesChecksum,
                        zones = activeZones
                    },
                    cancellationToken,
                    TimeSpan.FromSeconds(15));
                var status = response.RootElement.TryGetProperty("status", out var st) ? st.GetString() : null;
                if (string.Equals(status, "accepted", StringComparison.OrdinalIgnoreCase))
                {
                    logger.LogInformation("Updated navigation zones on robot {RobotId} for map {MapId}.", robotId, mapId);
                }
                else
                {
                    var msg = response.RootElement.TryGetProperty("message", out var mp) ? mp.GetString() : response.RootElement.GetRawText();
                    logger.LogWarning("Robot {RobotId} rejected zone update for map {MapId}: {Message}", robotId, mapId, msg);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Zone changes for map {MapId} were saved but not pushed to robot {RobotId}.",
                    mapId, robotId);
            }
        }
    }
}
