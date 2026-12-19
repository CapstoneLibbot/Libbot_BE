using LiBot.Application.Models;
using LiBot.Domain.Enums;

namespace LiBot.Application.Interfaces;

public interface ILibraryMapService
{
    Task<IReadOnlyList<MapResponse>> GetAllAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<MapResponse>> GetByFloorAsync(Guid floorId, MapStatus? status, CancellationToken cancellationToken);
    Task<IReadOnlyList<EndpointDto>> GetEndpointsByMapIdAsync(Guid mapId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ZoneDto>> GetZonesByMapIdAsync(Guid mapId, CancellationToken cancellationToken);
    Task<IReadOnlyList<SavedRobotMapResponse>> GetRobotMapsAsync(CancellationToken cancellationToken);
    Task<SavedRobotMapResponse?> GetLatestRobotMapAsync(CancellationToken cancellationToken);
    Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken);
    Task<MapResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<MapResponse> CreateAsync(MapWriteRequest request, CancellationToken cancellationToken);
    Task<MapResponse> CreateDraftAsync(Guid floorId, string name, Guid? sourceRobotId, CancellationToken cancellationToken);
    Task<MapResponse?> MarkReadyAsync(
        Guid mapId,
        int width,
        int height,
        double resolution,
        double originX,
        double originY,
        double originYaw,
        string storagePathPgm,
        string storagePathYaml,
        string storagePathPreview,
        string checksumSha256,
        CancellationToken cancellationToken);
    Task<MapResponse?> ArchiveAsync(Guid id, CancellationToken cancellationToken);
    Task<MapResponse?> RestoreAsync(Guid id, CancellationToken cancellationToken);
    Task<string?> RecomputeZonesChecksumAsync(Guid mapId, CancellationToken cancellationToken);
    Task<MapResponse?> UpdateAsync(Guid id, MapWriteRequest request, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}
