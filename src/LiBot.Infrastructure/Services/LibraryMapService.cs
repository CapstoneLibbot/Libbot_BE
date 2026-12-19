using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Library;

namespace LiBot.Infrastructure.Services;

public sealed class LibraryMapService(ILibraryMapRepository repository) : ILibraryMapService
{
    public async Task<IReadOnlyList<MapResponse>> GetAllAsync(CancellationToken cancellationToken)
    {
        var maps = await repository.GetAllAsync(cancellationToken);
        return maps.Select(ToResponse).ToList();
    }

    public async Task<IReadOnlyList<MapResponse>> GetByFloorAsync(
        Guid floorId,
        MapStatus? status,
        CancellationToken cancellationToken)
    {
        var maps = await repository.GetByFloorAsync(floorId, status, cancellationToken);
        return maps.Select(ToResponse).ToList();
    }

    public async Task<IReadOnlyList<EndpointDto>> GetEndpointsByMapIdAsync(Guid mapId, CancellationToken cancellationToken)
    {
        var endpoints = await repository.GetEndpointsByMapIdAsync(mapId, cancellationToken);
        return endpoints.Select(endpoint => ToResourceResponse<Endpoint, EndpointDto>(endpoint)).ToList();
    }

    public async Task<IReadOnlyList<ZoneDto>> GetZonesByMapIdAsync(Guid mapId, CancellationToken cancellationToken)
    {
        var zones = await repository.GetZonesByMapIdAsync(mapId, cancellationToken);
        return zones.Select(zone => ToResourceResponse<Zone, ZoneDto>(zone)).ToList();
    }

    public Task<IReadOnlyList<SavedRobotMapResponse>> GetRobotMapsAsync(CancellationToken cancellationToken) =>
        repository.GetRobotMapSummariesAsync(cancellationToken);

    public Task<SavedRobotMapResponse?> GetLatestRobotMapAsync(CancellationToken cancellationToken) =>
        repository.GetLatestRobotMapSummaryAsync(cancellationToken);

    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken) =>
        repository.ExistsAsync(id, cancellationToken);

    public async Task<MapResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var map = await repository.GetByIdAsync(id, tracking: false, cancellationToken);
        return map is null ? null : ToResponse(map);
    }

    public Task<MapResponse> CreateAsync(MapWriteRequest request, CancellationToken cancellationToken) =>
        CreateDraftAsync(request.FloorId, request.Name, null, cancellationToken);

    public async Task<MapResponse> CreateDraftAsync(
        Guid floorId,
        string name,
        Guid? sourceRobotId,
        CancellationToken cancellationToken)
    {
        if (floorId == Guid.Empty)
            throw new ArgumentException("floorId is required.", nameof(floorId));

        var map = new LibraryMap(name, floorId, sourceRobotId, MapStatus.DRAFT);
        await repository.AddAsync(map, cancellationToken);
        return ToResponse(map);
    }

    public async Task<MapResponse?> MarkReadyAsync(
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
        CancellationToken cancellationToken)
    {
        var map = await repository.GetByIdAsync(mapId, tracking: true, cancellationToken);
        if (map is null) return null;

        map.MarkReady(
            width,
            height,
            resolution,
            originX,
            originY,
            originYaw,
            storagePathPgm,
            storagePathYaml,
            storagePathPreview,
            checksumSha256);

        await repository.SaveChangesAsync(cancellationToken);
        return ToResponse(map);
    }

    public async Task<MapResponse?> ArchiveAsync(Guid id, CancellationToken cancellationToken)
    {
        var map = await repository.GetByIdAsync(id, tracking: true, cancellationToken);
        if (map is null) return null;
        if (await repository.HasRobotReferencesAsync(id, cancellationToken))
            throw new InvalidOperationException("Cannot archive a map that is currently assigned to a robot.");

        map.Archive();
        await repository.SaveChangesAsync(cancellationToken);
        return ToResponse(map);
    }

    public async Task<MapResponse?> RestoreAsync(Guid id, CancellationToken cancellationToken)
    {
        var map = await repository.GetByIdAsync(id, tracking: true, cancellationToken);
        if (map is null) return null;
        if (string.IsNullOrWhiteSpace(map.StoragePathPgm) || !File.Exists(map.StoragePathPgm) ||
            string.IsNullOrWhiteSpace(map.StoragePathYaml) || !File.Exists(map.StoragePathYaml))
        {
            throw new InvalidOperationException("Map files on disk are missing; cannot restore archived map.");
        }

        map.Restore();
        await repository.SaveChangesAsync(cancellationToken);
        return ToResponse(map);
    }

    public async Task<string?> RecomputeZonesChecksumAsync(Guid mapId, CancellationToken cancellationToken)
    {
        var map = await repository.GetByIdAsync(mapId, tracking: true, cancellationToken);
        if (map is null) return null;

        var zones = await repository.GetZonesByMapIdAsync(mapId, cancellationToken);
        var payload = JsonSerializer.Serialize(
            zones.Where(z => z.IsActive)
                .OrderBy(z => z.Id)
                .Select(z => new
                {
                    z.Id,
                    z.ZoneType,
                    z.MaxSpeed,
                    z.MinX,
                    z.MinY,
                    z.MaxX,
                    z.MaxY
                }));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        map.SetZonesChecksum(hash);
        await repository.SaveChangesAsync(cancellationToken);
        return hash;
    }

    public async Task<MapResponse?> UpdateAsync(Guid id, MapWriteRequest request, CancellationToken cancellationToken)
    {
        var map = await repository.GetByIdAsync(id, tracking: true, cancellationToken);
        if (map is null) return null;
        map.UpdateMetadata(request.Name, request.FloorId == Guid.Empty ? map.FloorId : request.FloorId);
        await repository.SaveChangesAsync(cancellationToken);
        return ToResponse(map);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var map = await repository.GetByIdAsync(id, tracking: true, cancellationToken);
        if (map is null) return false;
        if (map.Status != MapStatus.DRAFT)
            throw new InvalidOperationException("Only DRAFT maps can be permanently deleted. Archive READY maps instead.");
        if (await repository.HasRobotReferencesAsync(id, cancellationToken))
            throw new InvalidOperationException("Cannot delete a map referenced by a robot.");

        repository.Remove(map);
        await repository.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static MapResponse ToResponse(LibraryMap map) =>
        new(
            map.Id,
            map.Name,
            map.Width,
            map.Height,
            map.Resolution,
            map.OriginX,
            map.OriginY,
            map.OriginYaw,
            map.ChecksumSha256,
            map.ZonesChecksum,
            map.FloorId,
            map.SourceRobotId,
            map.Status.ToString(),
            map.CreatedAtUtc,
            map.Status == MapStatus.READY ? $"/api/maps/{map.Id}/preview" : null);

    private static TDto ToResourceResponse<TEntity, TDto>(TEntity entity)
        where TEntity : class
        where TDto : class, ILibraryResourceDto<TEntity>, new()
    {
        var dto = new TDto();
        dto.LoadFrom(entity);
        return dto;
    }
}
