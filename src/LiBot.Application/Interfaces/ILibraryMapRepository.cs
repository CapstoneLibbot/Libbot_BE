using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Domain.Library;

namespace LiBot.Application.Interfaces;

public interface ILibraryMapRepository
{
    Task<IReadOnlyList<LibraryMap>> GetAllAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<LibraryMap>> GetByFloorAsync(Guid floorId, MapStatus? status, CancellationToken cancellationToken);
    Task<IReadOnlyList<SavedRobotMapResponse>> GetRobotMapSummariesAsync(CancellationToken cancellationToken);
    Task<SavedRobotMapResponse?> GetLatestRobotMapSummaryAsync(CancellationToken cancellationToken);
    Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<Endpoint>> GetEndpointsByMapIdAsync(Guid mapId, CancellationToken cancellationToken);
    Task<IReadOnlyList<Zone>> GetZonesByMapIdAsync(Guid mapId, CancellationToken cancellationToken);
    Task<LibraryMap?> GetByIdAsync(Guid id, bool tracking, CancellationToken cancellationToken);
    Task<Guid?> GetFirstFloorIdAsync(CancellationToken cancellationToken);
    Task<int> CountByNameAsync(string name, CancellationToken cancellationToken);
    Task<bool> HasRobotReferencesAsync(Guid mapId, CancellationToken cancellationToken);
    Task AddAsync(LibraryMap map, CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
    void Remove(LibraryMap map);
    Task<MapReadinessSummary> GetReadinessSummaryAsync(Guid mapId, Guid floorId, CancellationToken cancellationToken);
    Task<IReadOnlyList<MapShelfAnchorDetail>> GetShelfAnchorDetailsAsync(Guid mapId, CancellationToken cancellationToken);
    Task<(ShelfAnchor? Anchor, string? Error, int StatusCode)> UpsertShelfAnchorAsync(
        Guid mapId,
        Guid floorId,
        Guid shelfId,
        Guid startEndpointId,
        Guid endEndpointId,
        CancellationToken cancellationToken);
    Task<bool> DeleteShelfAnchorAsync(Guid mapId, Guid shelfId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ShelfAnchor>> GetShelfAnchorsByMapIdAsync(Guid mapId, CancellationToken cancellationToken);
    Task<IReadOnlyList<MapRobotSnapshotItem>> GetActiveRobotsOnMapAsync(Guid mapId, CancellationToken cancellationToken);
    Task<IReadOnlyList<Job>> GetActiveJobsByMapIdAsync(Guid mapId, CancellationToken cancellationToken);
}
