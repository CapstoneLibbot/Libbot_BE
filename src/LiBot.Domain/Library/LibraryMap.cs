using LiBot.Domain.Common;
using LiBot.Domain.Enums;

namespace LiBot.Domain.Library;

public class LibraryMap : Entity
{
    public Guid FloorId { get; private set; }
    public Guid? SourceRobotId { get; private set; }
    public string Name { get; private set; }
    public MapStatus Status { get; private set; } = MapStatus.DRAFT;
    public int? Width { get; private set; }
    public int? Height { get; private set; }
    public double? Resolution { get; private set; }
    public double? OriginX { get; private set; }
    public double? OriginY { get; private set; }
    public double? OriginYaw { get; private set; }
    public string? StoragePathPgm { get; private set; }
    public string? StoragePathYaml { get; private set; }
    public string? StoragePathPreview { get; private set; }
    public string? ChecksumSha256 { get; private set; }
    public string? ZonesChecksum { get; private set; }

    private LibraryMap()
    {
        Name = string.Empty;
    }

    public LibraryMap(
        string name,
        Guid floorId,
        Guid? sourceRobotId = null,
        MapStatus status = MapStatus.DRAFT)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Map name is required.", nameof(name));
        if (floorId == Guid.Empty)
            throw new ArgumentException("Floor id is required.", nameof(floorId));

        FloorId = floorId;
        SourceRobotId = sourceRobotId;
        Name = name.Trim();
        Status = status;
    }

    public void MarkReady(
        int width,
        int height,
        double resolution,
        double originX,
        double originY,
        double originYaw,
        string storagePathPgm,
        string storagePathYaml,
        string storagePathPreview,
        string checksumSha256)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height));
        if (resolution <= 0)
            throw new ArgumentOutOfRangeException(nameof(resolution));
        if (string.IsNullOrWhiteSpace(storagePathPgm))
            throw new ArgumentException("PGM path is required.", nameof(storagePathPgm));
        if (string.IsNullOrWhiteSpace(storagePathYaml))
            throw new ArgumentException("YAML path is required.", nameof(storagePathYaml));
        if (string.IsNullOrWhiteSpace(storagePathPreview))
            throw new ArgumentException("Preview path is required.", nameof(storagePathPreview));
        if (string.IsNullOrWhiteSpace(checksumSha256))
            throw new ArgumentException("Checksum is required.", nameof(checksumSha256));

        Width = width;
        Height = height;
        Resolution = resolution;
        OriginX = originX;
        OriginY = originY;
        OriginYaw = originYaw;
        StoragePathPgm = storagePathPgm.Trim();
        StoragePathYaml = storagePathYaml.Trim();
        StoragePathPreview = storagePathPreview.Trim();
        ChecksumSha256 = checksumSha256.Trim();
        Status = MapStatus.READY;
        SetUpdated();
    }

    public void UpdateMetadata(string name, Guid floorId)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Map name is required.", nameof(name));
        if (floorId == Guid.Empty)
            throw new ArgumentException("Floor id is required.", nameof(floorId));

        Name = name.Trim();
        FloorId = floorId;
        SetUpdated();
    }

    public void SetZonesChecksum(string zonesChecksum)
    {
        ZonesChecksum = zonesChecksum?.Trim();
        SetUpdated();
    }

    public void Archive()
    {
        if (Status != MapStatus.READY)
            throw new InvalidOperationException("Only READY maps can be archived.");
        Status = MapStatus.ARCHIVED;
        SetUpdated();
    }

    public void Restore()
    {
        if (Status != MapStatus.ARCHIVED)
            throw new InvalidOperationException("Only ARCHIVED maps can be restored.");
        if (string.IsNullOrWhiteSpace(StoragePathPgm) ||
            string.IsNullOrWhiteSpace(StoragePathYaml) ||
            string.IsNullOrWhiteSpace(ChecksumSha256))
        {
            throw new InvalidOperationException("Cannot restore map without valid storage paths and checksum.");
        }
        Status = MapStatus.READY;
        SetUpdated();
    }

    public void AssignFloor(Guid floorId)
    {
        if (floorId == Guid.Empty)
            throw new ArgumentException("Floor id is required.", nameof(floorId));
        FloorId = floorId;
        SetUpdated();
    }
}
