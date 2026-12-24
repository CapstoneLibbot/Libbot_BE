using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Domain.Library;
using LiBot.Domain.Robot;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class LibraryMapRepository(LiBotDbContext db) : ILibraryMapRepository
{
    public async Task<IReadOnlyList<LibraryMap>> GetAllAsync(CancellationToken cancellationToken) =>
        await db.Maps.AsNoTracking()
            .OrderByDescending(map => map.CreatedAtUtc)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<LibraryMap>> GetByFloorAsync(
        Guid floorId,
        MapStatus? status,
        CancellationToken cancellationToken)
    {
        var query = db.Maps.AsNoTracking().Where(map => map.FloorId == floorId);
        if (status.HasValue)
            query = query.Where(map => map.Status == status.Value);

        return await query
            .OrderByDescending(map => map.CreatedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SavedRobotMapResponse>> GetRobotMapSummariesAsync(CancellationToken cancellationToken)
    {
        var rows = await db.Maps.AsNoTracking()
            .Where(map => map.Status == MapStatus.READY)
            .OrderByDescending(map => map.CreatedAtUtc)
            .Select(map => new { map.Id, map.Name, map.Width, map.Height, map.Status, map.CreatedAtUtc, map.ChecksumSha256 })
            .ToListAsync(cancellationToken);
        return rows.Select(row => new SavedRobotMapResponse(
            row.Id, row.Name, row.Width, row.Height, row.Status.ToString(), row.CreatedAtUtc, row.ChecksumSha256)).ToList();
    }

    public async Task<SavedRobotMapResponse?> GetLatestRobotMapSummaryAsync(CancellationToken cancellationToken)
    {
        var row = await db.Maps.AsNoTracking()
            .Where(map => map.Status == MapStatus.READY)
            .OrderByDescending(map => map.CreatedAtUtc)
            .Select(map => new { map.Id, map.Name, map.Width, map.Height, map.Status, map.CreatedAtUtc, map.ChecksumSha256 })
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : new SavedRobotMapResponse(
            row.Id, row.Name, row.Width, row.Height, row.Status.ToString(), row.CreatedAtUtc, row.ChecksumSha256);
    }

    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken) =>
        db.Maps.AsNoTracking().AnyAsync(map => map.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Endpoint>> GetEndpointsByMapIdAsync(Guid mapId, CancellationToken cancellationToken) =>
        await db.Endpoints.AsNoTracking()
            .Where(endpoint => endpoint.MapId == mapId)
            .OrderBy(endpoint => endpoint.Name)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Zone>> GetZonesByMapIdAsync(Guid mapId, CancellationToken cancellationToken) =>
        await db.Zones.AsNoTracking()
            .Where(zone => zone.MapId == mapId)
            .OrderBy(zone => zone.Name)
            .ToListAsync(cancellationToken);

    public Task<LibraryMap?> GetByIdAsync(Guid id, bool tracking, CancellationToken cancellationToken)
    {
        var maps = tracking ? db.Maps : db.Maps.AsNoTracking();
        return maps.FirstOrDefaultAsync(map => map.Id == id, cancellationToken);
    }

    public Task<int> CountByNameAsync(string name, CancellationToken cancellationToken) =>
        db.Maps.CountAsync(map => map.Name == name, cancellationToken);

    public Task<Guid?> GetFirstFloorIdAsync(CancellationToken cancellationToken) =>
        db.Floors.AsNoTracking().OrderBy(floor => floor.FloorNumber)
            .Select(floor => (Guid?)floor.Id).FirstOrDefaultAsync(cancellationToken);

    public Task<bool> HasRobotReferencesAsync(Guid mapId, CancellationToken cancellationToken) =>
        db.Robots.AsNoTracking().AnyAsync(
            robot => robot.DesiredActiveMapId == mapId || robot.ReportedActiveMapId == mapId,
            cancellationToken);

    public async Task AddAsync(LibraryMap map, CancellationToken cancellationToken)
    {
        await db.Maps.AddAsync(map, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    public void Remove(LibraryMap map) => db.Maps.Remove(map);

    public async Task<MapReadinessSummary> GetReadinessSummaryAsync(
        Guid mapId,
        Guid floorId,
        CancellationToken cancellationToken)
    {
        var endpoints = await db.Endpoints.AsNoTracking()
            .Where(e => e.MapId == mapId && e.IsActive)
            .Select(e => e.EndpointType)
            .ToListAsync(cancellationToken);

        var chargerCount = endpoints.Count(t => string.Equals(t, "CHARGER", StringComparison.OrdinalIgnoreCase));
        var parkCount = endpoints.Count(t => string.Equals(t, "PARK", StringComparison.OrdinalIgnoreCase));

        var floorShelves = await (
            from shelf in db.Shelves.AsNoTracking()
            join aisle in db.Aisles.AsNoTracking() on shelf.AisleId equals aisle.Id
            where aisle.FloorId == floorId && shelf.Status == ShelfStatus.Active
            orderby aisle.Name, shelf.Name
            select new { shelf.Id, shelf.Name, AisleName = aisle.Name }
        ).ToListAsync(cancellationToken);

        var anchoredShelfIds = (await (
            from a in db.ShelfAnchors.AsNoTracking()
            join se in db.Endpoints.AsNoTracking() on a.StartEndpointId equals se.Id
            where se.MapId == mapId
            select a.ShelfId
        ).ToListAsync(cancellationToken)).ToHashSet();

        var assignedRobotsCount = await db.Robots.AsNoTracking()
            .CountAsync(r => r.DesiredActiveMapId == mapId && r.ProvisioningState != RobotProvisioningStates.Decommissioned, cancellationToken);

        var shelves = floorShelves
            .Select(s => new MapShelfChecklistItem(s.Id, s.Name, s.AisleName, anchoredShelfIds.Contains(s.Id)))
            .ToList();

        return new MapReadinessSummary(chargerCount, parkCount, assignedRobotsCount, shelves);
    }

    public async Task<IReadOnlyList<MapShelfAnchorDetail>> GetShelfAnchorDetailsAsync(
        Guid mapId,
        CancellationToken cancellationToken) =>
        await (
            from a in db.ShelfAnchors.AsNoTracking()
            join s in db.Shelves.AsNoTracking() on a.ShelfId equals s.Id
            join aisle in db.Aisles.AsNoTracking() on s.AisleId equals aisle.Id
            join se in db.Endpoints.AsNoTracking() on a.StartEndpointId equals se.Id
            join ee in db.Endpoints.AsNoTracking() on a.EndEndpointId equals ee.Id
            where se.MapId == mapId && ee.MapId == mapId
            orderby aisle.Name, s.Name
            select new MapShelfAnchorDetail(
                a.Id, a.ShelfId, se.MapId, a.StartEndpointId, a.EndEndpointId,
                s.Name, aisle.Name, se.Name, ee.Name)
        ).ToListAsync(cancellationToken);

    public async Task<(ShelfAnchor? Anchor, string? Error, int StatusCode)> UpsertShelfAnchorAsync(
        Guid mapId,
        Guid floorId,
        Guid shelfId,
        Guid startEndpointId,
        Guid endEndpointId,
        CancellationToken cancellationToken)
    {
        var shelfExists = await (
            from shelf in db.Shelves.AsNoTracking()
            join aisle in db.Aisles.AsNoTracking() on shelf.AisleId equals aisle.Id
            where shelf.Id == shelfId && aisle.FloorId == floorId
            select shelf.Id
        ).AnyAsync(cancellationToken);
        if (!shelfExists)
            return (null, "Shelf was not found on this map's floor.", 404);

        var endpointsValid = await db.Endpoints.AsNoTracking()
            .CountAsync(e => e.MapId == mapId && (e.Id == startEndpointId || e.Id == endEndpointId), cancellationToken);
        if (endpointsValid < (startEndpointId == endEndpointId ? 1 : 2))
            return (null, "Start and end endpoints must belong to this map.", 400);

        var existing = await (
            from a in db.ShelfAnchors
            join se in db.Endpoints.AsNoTracking() on a.StartEndpointId equals se.Id
            where se.MapId == mapId && a.ShelfId == shelfId
            select a
        ).FirstOrDefaultAsync(cancellationToken);
        if (existing is null)
        {
            existing = new ShelfAnchor(shelfId, startEndpointId, endEndpointId);
            db.ShelfAnchors.Add(existing);
        }
        else
        {
            existing.UpdateEndpoints(startEndpointId, endEndpointId);
        }

        await db.SaveChangesAsync(cancellationToken);
        return (existing, null, 200);
    }

    public async Task<bool> DeleteShelfAnchorAsync(Guid mapId, Guid shelfId, CancellationToken cancellationToken)
    {
        var existing = await (
            from a in db.ShelfAnchors
            join se in db.Endpoints.AsNoTracking() on a.StartEndpointId equals se.Id
            where se.MapId == mapId && a.ShelfId == shelfId
            select a
        ).FirstOrDefaultAsync(cancellationToken);
        if (existing is null) return false;

        db.ShelfAnchors.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<ShelfAnchor>> GetShelfAnchorsByMapIdAsync(Guid mapId, CancellationToken cancellationToken) =>
        await (
            from a in db.ShelfAnchors.AsNoTracking()
            join se in db.Endpoints.AsNoTracking() on a.StartEndpointId equals se.Id
            where se.MapId == mapId
            select a
        ).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<MapRobotSnapshotItem>> GetActiveRobotsOnMapAsync(Guid mapId, CancellationToken cancellationToken) =>
        await db.Robots.AsNoTracking()
            .Where(r => r.ProvisioningState == RobotProvisioningStates.Active &&
                        (r.ReportedActiveMapId == mapId || r.DesiredActiveMapId == mapId))
            .Select(r => new MapRobotSnapshotItem(
                r.Id, r.Name, r.SerialNumber, r.ProvisioningState,
                r.ConnectionState, r.LocalizationState, r.DesiredActiveMapId, r.ReportedActiveMapId))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Job>> GetActiveJobsByMapIdAsync(Guid mapId, CancellationToken cancellationToken) =>
        await db.Jobs.AsNoTracking()
            .Where(j => j.MapId == mapId && (j.Status == "Pending" || j.Status == "Running"))
            .OrderByDescending(j => j.CreatedAtUtc)
            .ToListAsync(cancellationToken);
}
