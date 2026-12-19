using System.Text.Json;

namespace LiBot.Application.Models;

public record MapResponse(
    Guid Id,
    string Name,
    int? Width,
    int? Height,
    double? Resolution,
    double? OriginX,
    double? OriginY,
    double? OriginYaw,
    string? ChecksumSha256,
    string? ZonesChecksum,
    Guid FloorId,
    Guid? SourceRobotId,
    string Status,
    DateTime CreatedAtUtc,
    string? PreviewUrl = null,
    JsonElement? Data = null);
