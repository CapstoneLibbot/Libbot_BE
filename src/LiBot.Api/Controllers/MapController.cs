using LiBot.Api.Authentication;
using LiBot.Api.Filters;
using LiBot.Api.Services;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Library;
using LiBot.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Api.Controllers;

/// <summary>Quản lý bản đồ thư viện, file SLAM (.pgm/.yaml/preview), readiness và shelf anchors.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
[Route("api/maps")]
[WrapBaseResponse]
public sealed class MapController(
    ILibraryMapService maps,
    ILibraryMapRepository mapRepository,
    MapFileStorage storage,
    LiBotDbContext db,
    IRobotSessionRegistry sessions) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> GetAll(CancellationToken cancellationToken) =>
        Ok(await maps.GetAllAsync(cancellationToken));

    [HttpGet("/api/robot-runtimes/real/maps")]
    public async Task<IActionResult> GetRobotMaps(CancellationToken cancellationToken) =>
        Ok(await maps.GetRobotMapsAsync(cancellationToken));

    [HttpGet("{id:guid}")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var map = await maps.GetByIdAsync(id, cancellationToken);
        return map is null ? NotFound() : Ok(map);
    }

    [HttpGet("{id:guid}/endpoints")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<IActionResult> GetEndpoints(Guid id, CancellationToken cancellationToken)
    {
        if (!await maps.ExistsAsync(id, cancellationToken))
            return NotFound(new { message = "Map was not found." });
        return Ok(await maps.GetEndpointsByMapIdAsync(id, cancellationToken));
    }

    [HttpGet("{id:guid}/zones")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<IActionResult> GetZones(Guid id, CancellationToken cancellationToken)
    {
        if (!await maps.ExistsAsync(id, cancellationToken))
            return NotFound(new { message = "Map was not found." });
        return Ok(await maps.GetZonesByMapIdAsync(id, cancellationToken));
    }

    [HttpPost]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> Create(MapWriteRequest request, CancellationToken cancellationToken)
    {
        var map = await maps.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = map.Id }, map);
    }

    public sealed record UploadMapFilesJsonRequest(string PgmBase64, string YamlText);

    [HttpPost("/api/robots/{robotId:guid}/maps/{mapId:guid}/upload")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    [SkipBaseResponse]
    [RequestSizeLimit(64 * 1024 * 1024)]
    public async Task<IActionResult> UploadMapFiles(
        Guid robotId,
        Guid mapId,
        CancellationToken cancellationToken)
    {
        var mapEntity = await mapRepository.GetByIdAsync(mapId, tracking: false, cancellationToken);
        if (mapEntity is null)
            return NotFound(new { message = "Map was not found." });

        byte[] pgmBytes;
        byte[] yamlBytes;

        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync(cancellationToken);
            var pgmFile = form.Files.GetFile("pgm") ?? form.Files.GetFile("map_pgm");
            var yamlFile = form.Files.GetFile("yaml") ?? form.Files.GetFile("map_yaml");
            if (pgmFile is null || yamlFile is null)
                return BadRequest(new { message = "Both 'pgm' and 'yaml' files are required." });

            await using var pgmStream = new MemoryStream();
            await pgmFile.CopyToAsync(pgmStream, cancellationToken);
            pgmBytes = pgmStream.ToArray();

            await using var yamlStream = new MemoryStream();
            await yamlFile.CopyToAsync(yamlStream, cancellationToken);
            yamlBytes = yamlStream.ToArray();
        }
        else
        {
            var body = await Request.ReadFromJsonAsync<UploadMapFilesJsonRequest>(cancellationToken);
            if (body is null || string.IsNullOrWhiteSpace(body.PgmBase64) || string.IsNullOrWhiteSpace(body.YamlText))
                return BadRequest(new { message = "Both pgmBase64 and yamlText are required." });

            pgmBytes = Convert.FromBase64String(body.PgmBase64);
            yamlBytes = System.Text.Encoding.UTF8.GetBytes(body.YamlText);
        }

        try
        {
            var stored = await storage.SaveUploadedMapAsync(
                mapEntity.FloorId,
                mapId,
                pgmBytes,
                yamlBytes,
                cancellationToken);

            var ready = await maps.MarkReadyAsync(
                mapId,
                stored.Width,
                stored.Height,
                stored.Resolution,
                stored.OriginX,
                stored.OriginY,
                stored.OriginYaw,
                stored.StoragePathPgm,
                stored.StoragePathYaml,
                stored.StoragePathPreview,
                stored.ChecksumSha256,
                cancellationToken);

            return Ok(ready);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = $"Failed to process map files: {ex.Message}" });
        }
    }

    [HttpGet("{id:guid}/files")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    [SkipBaseResponse]
    public async Task<IActionResult> GetMapFiles(
        Guid id,
        [FromQuery] bool includeContent = false,
        CancellationToken cancellationToken = default)
    {
        var map = await mapRepository.GetByIdAsync(id, tracking: false, cancellationToken);
        if (map is null)
            return NotFound(new { message = "Map was not found." });
        if (map.Status == MapStatus.DRAFT || string.IsNullOrWhiteSpace(map.StoragePathPgm) || string.IsNullOrWhiteSpace(map.StoragePathYaml))
            return Conflict(new { message = "Map files are not available yet." });
        if (!System.IO.File.Exists(map.StoragePathPgm) || !System.IO.File.Exists(map.StoragePathYaml))
            return NotFound(new { message = "Map files are missing on disk." });

        string? pgmBase64 = null;
        string? yamlText = null;
        if (includeContent)
        {
            pgmBase64 = Convert.ToBase64String(await System.IO.File.ReadAllBytesAsync(map.StoragePathPgm, cancellationToken));
            yamlText = await System.IO.File.ReadAllTextAsync(map.StoragePathYaml, cancellationToken);
        }

        return Ok(new
        {
            mapId = map.Id,
            floorId = map.FloorId,
            checksumSha256 = map.ChecksumSha256,
            zonesChecksum = map.ZonesChecksum,
            pgmUrl = $"/api/maps/{map.Id}/file/pgm",
            yamlUrl = $"/api/maps/{map.Id}/file/yaml",
            previewUrl = $"/api/maps/{map.Id}/preview",
            pgmBase64,
            yamlText
        });
    }

    [HttpGet("{id:guid}/file/{kind}")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    [SkipBaseResponse]
    public async Task<IActionResult> DownloadMapFile(Guid id, string kind, CancellationToken cancellationToken)
    {
        var map = await mapRepository.GetByIdAsync(id, tracking: false, cancellationToken);
        if (map is null) return NotFound();

        var path = kind.Trim().ToLowerInvariant() switch
        {
            "pgm" => map.StoragePathPgm,
            "yaml" => map.StoragePathYaml,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
            return NotFound(new { message = "Requested map file not found." });

        var contentType = kind.Equals("yaml", StringComparison.OrdinalIgnoreCase)
            ? "text/yaml"
            : "application/octet-stream";
        return PhysicalFile(path, contentType, Path.GetFileName(path));
    }

    [HttpGet("{id:guid}/preview")]
    [Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
    public async Task<IActionResult> GetPreview(Guid id, CancellationToken cancellationToken)
    {
        var map = await mapRepository.GetByIdAsync(id, tracking: false, cancellationToken);
        if (map is null || string.IsNullOrWhiteSpace(map.StoragePathPreview) || !System.IO.File.Exists(map.StoragePathPreview))
            return NotFound();

        return PhysicalFile(map.StoragePathPreview, "image/png");
    }

    [HttpPost("{id:guid}/archive")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> Archive(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var map = await maps.ArchiveAsync(id, cancellationToken);
            return map is null ? NotFound() : Ok(map);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpPost("{id:guid}/restore")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> Restore(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var map = await maps.RestoreAsync(id, cancellationToken);
            return map is null ? NotFound() : Ok(map);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpGet("{id:guid}/readiness")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> GetReadiness(Guid id, CancellationToken cancellationToken)
    {
        var map = await mapRepository.GetByIdAsync(id, tracking: false, cancellationToken);
        if (map is null) return NotFound(new { message = "Map was not found." });

        var endpoints = await db.Endpoints.AsNoTracking()
            .Where(e => e.MapId == id && e.IsActive)
            .ToListAsync(cancellationToken);

        var chargerCount = endpoints.Count(e => string.Equals(e.EndpointType, "CHARGER", StringComparison.OrdinalIgnoreCase));
        var parkCount = endpoints.Count(e => string.Equals(e.EndpointType, "PARK", StringComparison.OrdinalIgnoreCase));

        var floorShelves = await (
            from shelf in db.Shelves.AsNoTracking()
            join aisle in db.Aisles.AsNoTracking() on shelf.AisleId equals aisle.Id
            where aisle.FloorId == map.FloorId && shelf.Status == ShelfStatus.Active
            orderby aisle.Name, shelf.Name
            select new { shelf.Id, shelf.Name, AisleName = aisle.Name }
        ).ToListAsync(cancellationToken);

        var anchoredShelfIds = (await db.ShelfAnchors.AsNoTracking()
            .Where(a => a.MapId == id)
            .Select(a => a.ShelfId)
            .ToListAsync(cancellationToken)).ToHashSet();

        var assignedRobotsCount = await db.Robots.AsNoTracking()
            .CountAsync(r => r.DesiredActiveMapId == id && r.ProvisioningState != "DECOMMISSIONED", cancellationToken);

        var shelfChecklist = floorShelves.Select(s => new
        {
            shelfId = s.Id,
            shelfName = s.Name,
            aisleName = s.AisleName,
            anchored = anchoredShelfIds.Contains(s.Id)
        }).ToList();

        return Ok(new
        {
            mapId = id,
            status = map.Status.ToString(),
            canActivate = map.Status == MapStatus.READY && chargerCount >= 1 && parkCount >= 1,
            chargerCount,
            parkCount,
            assignedRobotsCount,
            parkWarning = assignedRobotsCount > parkCount
                ? $"Assigned robots ({assignedRobotsCount}) exceed PARK endpoints ({parkCount})."
                : null,
            shelves = shelfChecklist,
            unanchoredShelvesCount = shelfChecklist.Count(s => !s.anchored)
        });
    }

    [HttpGet("{id:guid}/shelf-anchors")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> GetShelfAnchors(Guid id, CancellationToken cancellationToken)
    {
        if (!await maps.ExistsAsync(id, cancellationToken))
            return NotFound(new { message = "Map was not found." });

        var anchors = await (
            from a in db.ShelfAnchors.AsNoTracking()
            join s in db.Shelves.AsNoTracking() on a.ShelfId equals s.Id
            join aisle in db.Aisles.AsNoTracking() on s.AisleId equals aisle.Id
            join se in db.Endpoints.AsNoTracking() on a.StartEndpointId equals se.Id
            join ee in db.Endpoints.AsNoTracking() on a.EndEndpointId equals ee.Id
            where a.MapId == id
            orderby aisle.Name, s.Name
            select new
            {
                a.Id,
                a.ShelfId,
                a.MapId,
                a.StartEndpointId,
                a.EndEndpointId,
                ShelfName = s.Name,
                AisleName = aisle.Name,
                StartEndpointName = se.Name,
                EndEndpointName = ee.Name
            }
        ).ToListAsync(cancellationToken);
        return Ok(anchors);
    }

    public sealed record UpsertShelfAnchorRequest(Guid StartEndpointId, Guid EndEndpointId);

    [HttpPut("{id:guid}/shelf-anchors/{shelfId:guid}")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> UpsertShelfAnchor(
        Guid id,
        Guid shelfId,
        [FromBody] UpsertShelfAnchorRequest request,
        CancellationToken cancellationToken)
    {
        var map = await mapRepository.GetByIdAsync(id, tracking: false, cancellationToken);
        if (map is null) return NotFound(new { message = "Map was not found." });
        if (map.Status != MapStatus.READY)
            return Conflict(new { message = "Shelf anchors can only be configured on a READY map." });

        var shelfExists = await (
            from shelf in db.Shelves.AsNoTracking()
            join aisle in db.Aisles.AsNoTracking() on shelf.AisleId equals aisle.Id
            where shelf.Id == shelfId && aisle.FloorId == map.FloorId
            select shelf.Id
        ).AnyAsync(cancellationToken);
        if (!shelfExists)
            return NotFound(new { message = "Shelf was not found on this map's floor." });

        var endpointsValid = await db.Endpoints.AsNoTracking()
            .CountAsync(e => e.MapId == id && (e.Id == request.StartEndpointId || e.Id == request.EndEndpointId), cancellationToken);
        if (endpointsValid < (request.StartEndpointId == request.EndEndpointId ? 1 : 2))
            return BadRequest(new { message = "Start and end endpoints must belong to this map." });

        var existing = await db.ShelfAnchors
            .FirstOrDefaultAsync(a => a.MapId == id && a.ShelfId == shelfId, cancellationToken);
        if (existing is null)
        {
            existing = new ShelfAnchor(shelfId, id, request.StartEndpointId, request.EndEndpointId);
            db.ShelfAnchors.Add(existing);
        }
        else
        {
            existing.UpdateEndpoints(request.StartEndpointId, request.EndEndpointId);
        }

        await db.SaveChangesAsync(cancellationToken);
        return Ok(existing);
    }

    [HttpDelete("{id:guid}/shelf-anchors/{shelfId:guid}")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> DeleteShelfAnchor(Guid id, Guid shelfId, CancellationToken cancellationToken)
    {
        var existing = await db.ShelfAnchors
            .FirstOrDefaultAsync(a => a.MapId == id && a.ShelfId == shelfId, cancellationToken);
        if (existing is null) return NotFound();

        db.ShelfAnchors.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpGet("{id:guid}/operations-snapshot")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> GetOperationsSnapshot(Guid id, CancellationToken cancellationToken)
    {
        var map = await maps.GetByIdAsync(id, cancellationToken);
        if (map is null) return NotFound(new { message = "Map was not found." });

        var endpoints = await maps.GetEndpointsByMapIdAsync(id, cancellationToken);
        var zones = await maps.GetZonesByMapIdAsync(id, cancellationToken);
        var anchors = await db.ShelfAnchors.AsNoTracking().Where(a => a.MapId == id).ToListAsync(cancellationToken);

        var robots = await db.Robots.AsNoTracking()
            .Where(r => r.ProvisioningState == "ACTIVE" &&
                        (r.ReportedActiveMapId == id || r.DesiredActiveMapId == id))
            .Select(r => new
            {
                r.Id,
                r.Name,
                r.SerialNumber,
                r.ProvisioningState,
                r.ConnectionState,
                r.LocalizationState,
                r.DesiredActiveMapId,
                r.ReportedActiveMapId
            })
            .ToListAsync(cancellationToken);

        var robotList = robots.Select(r =>
        {
            var session = sessions.Get(r.Id);
            return new
            {
                r.Id,
                r.Name,
                r.SerialNumber,
                r.ProvisioningState,
                r.ConnectionState,
                r.LocalizationState,
                r.DesiredActiveMapId,
                r.ReportedActiveMapId,
                session = session is null ? null : new
                {
                    pose = session.LatestTelemetry?.Pose,
                    twist = session.LatestTelemetry?.Twist,
                    battery = session.BatteryPct ?? session.LatestTelemetry?.Battery,
                    navigationState = session.LatestTelemetry?.NavigationState,
                    session.NavigationReady,
                    session.MappingActive,
                    session.NavigationActive,
                    activeGoalId = session.LatestTelemetry?.ActiveGoalId,
                    plannedPath = session.LatestTelemetry?.PlannedPath,
                    error = session.LatestTelemetry?.Error
                }
            };
        }).ToList();

        var activeJobs = await db.Jobs.AsNoTracking()
            .Where(j => j.MapId == id && (j.Status == "Pending" || j.Status == "Running"))
            .OrderByDescending(j => j.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return Ok(new
        {
            map,
            endpoints,
            zones,
            shelfAnchors = anchors,
            robots = robotList,
            activeJobs
        });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> Update(Guid id, MapWriteRequest request, CancellationToken cancellationToken)
    {
        var map = await maps.UpdateAsync(id, request, cancellationToken);
        return map is null ? NotFound() : Ok(map);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            return await maps.DeleteAsync(id, cancellationToken) ? NoContent() : NotFound();
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }
}
