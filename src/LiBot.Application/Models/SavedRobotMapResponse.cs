namespace LiBot.Application.Models;

public record SavedRobotMapResponse(
    Guid Id,
    string Name,
    int? Width,
    int? Height,
    string Status,
    DateTime CreatedAtUtc,
    string? ChecksumSha256 = null);
