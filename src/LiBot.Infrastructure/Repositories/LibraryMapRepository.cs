using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Library;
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
}
