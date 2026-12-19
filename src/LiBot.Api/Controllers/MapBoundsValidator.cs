using System.Text.Json;
using LiBot.Application.Models;

namespace LiBot.Api.Controllers;

internal static class MapBoundsValidator
{
    public static bool Contains(MapResponse map, double x, double y)
    {
        var width = map.Width ?? 0;
        var height = map.Height ?? 0;
        if (width <= 0 || height <= 0)
            return false;

        if (!TryGetGrid(map, out var resolution, out var originX, out var originY, out var originYaw))
            return x >= 0 && y >= 0 && x <= width && y <= height;

        var cosine = Math.Cos(originYaw);
        var sine = Math.Sin(originYaw);
        var dx = x - originX;
        var dy = y - originY;
        var localX = cosine * dx + sine * dy;
        var localY = -sine * dx + cosine * dy;
        return localX >= 0 && localY >= 0
            && localX <= width * resolution
            && localY <= height * resolution;
    }

    public static bool Contains(MapResponse map, double minX, double minY, double maxX, double maxY)
    {
        var width = map.Width ?? 0;
        var height = map.Height ?? 0;
        if (width <= 0 || height <= 0)
            return false;

        if (!TryGetGrid(map, out var resolution, out var originX, out var originY, out var originYaw))
            return minX >= 0 && minY >= 0 && maxX <= width && maxY <= height;

        var cosine = Math.Cos(originYaw);
        var sine = Math.Sin(originYaw);
        var corners = new[]
        {
            (0d, 0d), (width * resolution, 0d),
            (0d, height * resolution), (width * resolution, height * resolution)
        }.Select(point => (
            X: originX + cosine * point.Item1 - sine * point.Item2,
            Y: originY + sine * point.Item1 + cosine * point.Item2)).ToArray();

        return minX >= corners.Min(point => point.X) && maxX <= corners.Max(point => point.X)
            && minY >= corners.Min(point => point.Y) && maxY <= corners.Max(point => point.Y);
    }

    public static bool ContainsZone(
        MapResponse map,
        double minX,
        double minY,
        double maxX,
        double maxY,
        double? width,
        double? height,
        double rotationAngle)
    {
        if (width is null || height is null)
            return Contains(map, minX, minY, maxX, maxY);

        var centerX = (minX + maxX) / 2;
        var centerY = (minY + maxY) / 2;
        var halfWidth = width.Value / 2;
        var halfHeight = height.Value / 2;
        var cosine = Math.Cos(rotationAngle);
        var sine = Math.Sin(rotationAngle);
        var corners = new[]
        {
            (-halfWidth, -halfHeight), (-halfWidth, halfHeight),
            (halfWidth, -halfHeight), (halfWidth, halfHeight),
        };

        return corners.All(point => Contains(
            map,
            centerX + cosine * point.Item1 - sine * point.Item2,
            centerY + sine * point.Item1 + cosine * point.Item2));
    }

    private static bool TryGetGrid(
        MapResponse map,
        out double resolution,
        out double originX,
        out double originY,
        out double originYaw)
    {
        resolution = map.Resolution ?? 0;
        originX = map.OriginX ?? 0;
        originY = map.OriginY ?? 0;
        originYaw = map.OriginYaw ?? 0;
        if (map.Resolution is > 0 && map.OriginX is not null && map.OriginY is not null)
            return double.IsFinite(resolution) && double.IsFinite(originX) && double.IsFinite(originY) && double.IsFinite(originYaw);

        if (map.Data is not { } data || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("resolution", out var resolutionValue)
            || !resolutionValue.TryGetDouble(out resolution)
            || !double.IsFinite(resolution)
            || resolution <= 0
            || !data.TryGetProperty("origin", out var origin)
            || origin.ValueKind != JsonValueKind.Array
            || origin.GetArrayLength() < 3)
            return false;

        var values = origin.EnumerateArray().Take(3).ToArray();
        return values[0].TryGetDouble(out originX)
            && values[1].TryGetDouble(out originY)
            && values[2].TryGetDouble(out originYaw)
            && double.IsFinite(originX)
            && double.IsFinite(originY)
            && double.IsFinite(originYaw);
    }
}
