using System.Globalization;
using System.IO.Compression;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LiBot.Api.Services;

public sealed class MapFileStorage(IConfiguration configuration)
{
    public string StorageRoot =>
        configuration["Maps:StorageRoot"]
        ?? Environment.GetEnvironmentVariable("LIBBOT_MAPS_STORAGE_ROOT")
        ?? (OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "libbot", "maps")
            : "/var/lib/libbot/maps");

    public string GetMapDirectory(Guid floorId, Guid mapId) =>
        Path.Combine(StorageRoot, $"floor-{floorId:D}", mapId.ToString("D"));

    public async Task<StoredMapArtifacts> SaveUploadedMapAsync(
        Guid floorId,
        Guid mapId,
        byte[] pgmBytes,
        byte[] yamlBytes,
        CancellationToken cancellationToken)
    {
        var dir = GetMapDirectory(floorId, mapId);
        Directory.CreateDirectory(dir);

        var pgmPath = Path.Combine(dir, "map.pgm");
        var yamlPath = Path.Combine(dir, "map.yaml");
        var previewPath = Path.Combine(dir, "preview.png");

        var (rawWidth, rawHeight, rawPixels) = ParsePgm(pgmBytes);
        var rawYamlText = Encoding.UTF8.GetString(yamlBytes);
        var (resolution, rawOriginX, rawOriginY, rawOriginYaw) = ParseYaml(rawYamlText);

        var angleRad = DetectDominantWallAngleRad(rawWidth, rawHeight, rawPixels);
        var (width, height, pixels, originX, originY, originYaw) = RotateAndCropMap(
            rawWidth,
            rawHeight,
            rawPixels,
            angleRad,
            resolution,
            rawOriginX,
            rawOriginY,
            rawOriginYaw);

        var normalizedPgmBytes = EncodePgm(width, height, pixels);
        var normalizedYamlBytes = Encoding.UTF8.GetBytes(BuildNormalizedYaml(rawYamlText, originX, originY));
        var previewPixels = CreateCleanPreviewPixels(width, height, pixels);
        var pngBytes = EncodeRgbaPreviewPng(width, height, previewPixels);

        await File.WriteAllBytesAsync(pgmPath, normalizedPgmBytes, cancellationToken);
        await File.WriteAllBytesAsync(yamlPath, normalizedYamlBytes, cancellationToken);
        await File.WriteAllBytesAsync(previewPath, pngBytes, cancellationToken);

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(normalizedPgmBytes);
        sha.AppendData(normalizedYamlBytes);
        var checksum = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();

        return new StoredMapArtifacts(
            width,
            height,
            resolution,
            originX,
            originY,
            originYaw,
            pgmPath,
            yamlPath,
            previewPath,
            checksum);
    }

    private static (int Width, int Height, byte[] Pixels) ParsePgm(byte[] pgmBytes)
    {
        var index = 0;
        string ReadToken()
        {
            while (index < pgmBytes.Length)
            {
                if (pgmBytes[index] == (byte)'#')
                {
                    while (index < pgmBytes.Length && pgmBytes[index] != (byte)'\n')
                        index++;
                    continue;
                }
                if (char.IsWhiteSpace((char)pgmBytes[index]))
                {
                    index++;
                    continue;
                }
                break;
            }
            var start = index;
            while (index < pgmBytes.Length && !char.IsWhiteSpace((char)pgmBytes[index]))
                index++;
            return Encoding.ASCII.GetString(pgmBytes, start, index - start);
        }

        var magic = ReadToken();
        if (magic is not ("P5" or "P2"))
            throw new InvalidOperationException($"Unsupported PGM format '{magic}'. Expected P5 or P2.");

        var width = int.Parse(ReadToken(), CultureInfo.InvariantCulture);
        var height = int.Parse(ReadToken(), CultureInfo.InvariantCulture);
        var maxVal = int.Parse(ReadToken(), CultureInfo.InvariantCulture);
        if (width <= 0 || height <= 0 || maxVal <= 0)
            throw new InvalidOperationException("Invalid PGM header dimensions.");

        var total = width * height;
        var pixels = new byte[total];

        if (magic == "P5")
        {
            if (index < pgmBytes.Length && char.IsWhiteSpace((char)pgmBytes[index]))
                index++;
            var available = Math.Min(total, pgmBytes.Length - index);
            if (available < total)
                throw new InvalidOperationException("PGM binary payload is truncated.");
            Buffer.BlockCopy(pgmBytes, index, pixels, 0, total);
        }
        else
        {
            for (var i = 0; i < total; i++)
                pixels[i] = (byte)Math.Clamp(int.Parse(ReadToken(), CultureInfo.InvariantCulture), 0, 255);
        }

        return (width, height, pixels);
    }

    private static (double Resolution, double OriginX, double OriginY, double OriginYaw) ParseYaml(string yamlText)
    {
        var resMatch = Regex.Match(yamlText, @"resolution\s*:\s*([+-]?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)", RegexOptions.IgnoreCase);
        var originMatch = Regex.Match(
            yamlText,
            @"origin\s*:\s*\[\s*([+-]?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)\s*,\s*([+-]?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)\s*,\s*([+-]?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)\s*\]",
            RegexOptions.IgnoreCase);

        var resolution = resMatch.Success
            ? double.Parse(resMatch.Groups[1].Value, CultureInfo.InvariantCulture)
            : 0.05;
        var originX = originMatch.Success ? double.Parse(originMatch.Groups[1].Value, CultureInfo.InvariantCulture) : 0.0;
        var originY = originMatch.Success ? double.Parse(originMatch.Groups[2].Value, CultureInfo.InvariantCulture) : 0.0;
        var originYaw = originMatch.Success ? double.Parse(originMatch.Groups[3].Value, CultureInfo.InvariantCulture) : 0.0;

        return (resolution, originX, originY, originYaw);
    }

    private static double DetectDominantWallAngleRad(int width, int height, byte[] pixels)
    {
        if (width < 5 || height < 5)
            return 0.0;

        const int binCount = 180; // 0.5 deg per bin across (-45, +45]
        var histogram = new double[binCount];
        var edgeCount = 0;
        var totalWeight = 0.0;

        for (var y = 1; y < height - 1; y++)
        {
            var row = y * width;
            for (var x = 1; x < width - 1; x++)
            {
                if (pixels[row + x] > 60)
                    continue;

                var p00 = 255 - pixels[(y - 1) * width + (x - 1)];
                var p01 = 255 - pixels[(y - 1) * width + x];
                var p02 = 255 - pixels[(y - 1) * width + (x + 1)];
                var p10 = 255 - pixels[row + (x - 1)];
                var p12 = 255 - pixels[row + (x + 1)];
                var p20 = 255 - pixels[(y + 1) * width + (x - 1)];
                var p21 = 255 - pixels[(y + 1) * width + x];
                var p22 = 255 - pixels[(y + 1) * width + (x + 1)];

                var gx = -p00 + p02 - 2 * p10 + 2 * p12 - p20 + p22;
                var gy = -p00 - 2 * p01 - p02 + p20 + 2 * p21 + p22;
                var mag = Math.Sqrt((double)gx * gx + (double)gy * gy);
                if (mag < 120.0)
                    continue;

                var tangentDeg = (Math.Atan2(gy, gx) + Math.PI / 2.0) * (180.0 / Math.PI);
                // Fold modulo 90 degrees into (-45, 45]
                var folded = ((tangentDeg % 90.0) + 90.0) % 90.0;
                if (folded > 45.0)
                    folded -= 90.0;

                var bin = (int)Math.Floor((folded + 45.0) * 2.0);
                if (bin < 0) bin = 0;
                if (bin >= binCount) bin = binCount - 1;

                histogram[bin] += mag;
                totalWeight += mag;
                edgeCount++;
            }
        }

        if (edgeCount < 30 || totalWeight <= 0.0)
            return 0.0;

        // Smooth circularly with 3-bin window
        var bestBin = 0;
        var bestScore = -1.0;
        for (var i = 0; i < binCount; i++)
        {
            var prev = (i - 1 + binCount) % binCount;
            var next = (i + 1) % binCount;
            var score = histogram[prev] + histogram[i] * 2.0 + histogram[next];
            if (score > bestScore)
            {
                bestScore = score;
                bestBin = i;
            }
        }

        // Compute weighted average within +/- 3 bins (+/- 1.5 deg) of peak
        var peakWeight = 0.0;
        var weightedDeg = 0.0;
        var peakCenter = -45.0 + (bestBin + 0.5) * 0.5;
        for (var offset = -6; offset <= 6; offset++)
        {
            var idx = (bestBin + offset + binCount) % binCount;
            var deg = -45.0 + (idx + 0.5) * 0.5;
            var diff = deg - peakCenter;
            if (diff > 45.0) diff -= 90.0;
            if (diff < -45.0) diff += 90.0;

            var w = histogram[idx];
            weightedDeg += (peakCenter + diff) * w;
            peakWeight += w;
        }

        if (peakWeight <= 0.0 || peakWeight / totalWeight < 0.12)
            return 0.0;

        var finalDeg = weightedDeg / peakWeight;
        if (Math.Abs(finalDeg) < 0.8)
            return 0.0;

        return finalDeg * (Math.PI / 180.0);
    }

    private static (int Width, int Height, byte[] Pixels, double OriginX, double OriginY, double OriginYaw) RotateAndCropMap(
        int width,
        int height,
        byte[] pixels,
        double angleRad,
        double resolution,
        double originX,
        double originY,
        double originYaw)
    {
        var cosA = Math.Cos(angleRad);
        var sinA = Math.Sin(angleRad);

        var rotW = angleRad == 0.0
            ? width
            : Math.Max(1, (int)Math.Ceiling(Math.Abs(width * cosA) + Math.Abs(height * sinA)));
        var rotH = angleRad == 0.0
            ? height
            : Math.Max(1, (int)Math.Ceiling(Math.Abs(width * sinA) + Math.Abs(height * cosA)));

        var srcCx = width / 2.0;
        var srcCy = height / 2.0;
        var rotCx = rotW / 2.0;
        var rotCy = rotH / 2.0;

        var rotated = angleRad == 0.0 ? pixels : new byte[rotW * rotH];
        if (angleRad != 0.0)
        {
            for (var ry = 0; ry < rotH; ry++)
            {
                var dy = ry - rotCy;
                var rowOffset = ry * rotW;
                for (var rx = 0; rx < rotW; rx++)
                {
                    var dx = rx - rotCx;
                    var sx = (int)Math.Round(srcCx + dx * cosA - dy * sinA);
                    var sy = (int)Math.Round(srcCy + dx * sinA + dy * cosA);
                    rotated[rowOffset + rx] = (sx >= 0 && sx < width && sy >= 0 && sy < height)
                        ? pixels[sy * width + sx]
                        : (byte)205;
                }
            }
        }

        // Crop excess unknown (205) border while preserving a small margin
        var minX = rotW;
        var minY = rotH;
        var maxX = -1;
        var maxY = -1;
        for (var ry = 0; ry < rotH; ry++)
        {
            var rowOffset = ry * rotW;
            for (var rx = 0; rx < rotW; rx++)
            {
                var val = rotated[rowOffset + rx];
                if (val <= 60 || val >= 230)
                {
                    if (rx < minX) minX = rx;
                    if (rx > maxX) maxX = rx;
                    if (ry < minY) minY = ry;
                    if (ry > maxY) maxY = ry;
                }
            }
        }

        if (maxX < minX || maxY < minY)
        {
            minX = 0;
            minY = 0;
            maxX = rotW - 1;
            maxY = rotH - 1;
        }
        else
        {
            const int padding = 10;
            minX = Math.Max(0, minX - padding);
            minY = Math.Max(0, minY - padding);
            maxX = Math.Min(rotW - 1, maxX + padding);
            maxY = Math.Min(rotH - 1, maxY + padding);
        }

        var cropW = maxX - minX + 1;
        var cropH = maxY - minY + 1;
        var cropped = new byte[cropW * cropH];
        for (var cy = 0; cy < cropH; cy++)
        {
            Buffer.BlockCopy(rotated, (minY + cy) * rotW + minX, cropped, cy * cropW, cropW);
        }

        // Map bottom-left corner (0, cropH) of cropped image back to original world coordinates
        var cornerRx = (double)minX;
        var cornerRy = (double)(minY + cropH);
        var cDx = cornerRx - rotCx;
        var cDy = cornerRy - rotCy;
        var origPx = srcCx + cDx * cosA - cDy * sinA;
        var origPy = srcCy + cDx * sinA + cDy * cosA;

        var mx = origPx * resolution;
        var my = (height - origPy) * resolution;
        var newOriginX = Math.Round(originX + mx * Math.Cos(originYaw) - my * Math.Sin(originYaw), 4);
        var newOriginY = Math.Round(originY + mx * Math.Sin(originYaw) + my * Math.Cos(originYaw), 4);

        return (cropW, cropH, cropped, newOriginX, newOriginY, 0.0);
    }

    private static byte[] EncodePgm(int width, int height, byte[] pixels)
    {
        var header = Encoding.ASCII.GetBytes($"P5\n{width} {height}\n255\n");
        var result = new byte[header.Length + pixels.Length];
        Buffer.BlockCopy(header, 0, result, 0, header.Length);
        Buffer.BlockCopy(pixels, 0, result, header.Length, pixels.Length);
        return result;
    }

    private static string BuildNormalizedYaml(string yamlText, double originX, double originY)
    {
        var originLine = string.Format(CultureInfo.InvariantCulture, "origin: [{0:0.####}, {1:0.####}, 0.0]", originX, originY);
        var updated = Regex.IsMatch(yamlText, @"(?m)^origin\s*:.*$")
            ? Regex.Replace(yamlText, @"(?m)^origin\s*:.*$", originLine)
            : $"{yamlText.TrimEnd()}\n{originLine}\n";

        if (Regex.IsMatch(updated, @"(?m)^image\s*:.*$"))
            updated = Regex.Replace(updated, @"(?m)^image\s*:.*$", "image: map.pgm");

        return updated;
    }

    private static byte[] CreateCleanPreviewPixels(int width, int height, byte[] pixels)
    {
        var preview = (byte[])pixels.Clone();
        if (width < 3 || height < 3)
            return preview;

        // Despeckle isolated 1px occupied noise only for preview.png (never modifies map.pgm)
        for (var y = 1; y < height - 1; y++)
        {
            var row = y * width;
            for (var x = 1; x < width - 1; x++)
            {
                if (pixels[row + x] > 60)
                    continue;

                var neighbors = 0;
                for (var dy = -1; dy <= 1; dy++)
                {
                    var nRow = (y + dy) * width;
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        if (pixels[nRow + x + dx] <= 60)
                            neighbors++;
                    }
                }

                if (neighbors < 2)
                    preview[row + x] = 254;
            }
        }

        return preview;
    }

    private static byte[] EncodeRgbaPreviewPng(int width, int height, byte[] pixels)
    {
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]); // PNG signature

        using (var ihdr = new MemoryStream())
        {
            WriteBigEndian(ihdr, width);
            WriteBigEndian(ihdr, height);
            ihdr.WriteByte(8); // bit depth
            ihdr.WriteByte(6); // RGBA
            ihdr.WriteByte(0); // compression
            ihdr.WriteByte(0); // filter
            ihdr.WriteByte(0); // interlace
            WriteChunk(output, "IHDR", ihdr.ToArray());
        }

        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                var row = new byte[1 + width * 4];
                for (var y = 0; y < height; y++)
                {
                    row[0] = 0; // filter None
                    var srcRow = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var val = pixels[srcRow + x];
                        var dst = 1 + x * 4;
                        if (val <= 60)
                        {
                            // Occupied wall: slate-900 (#0F172A)
                            row[dst] = 15;
                            row[dst + 1] = 23;
                            row[dst + 2] = 42;
                            row[dst + 3] = 255;
                        }
                        else if (val >= 230)
                        {
                            // Free space: crisp white (#FFFFFF)
                            row[dst] = 255;
                            row[dst + 1] = 255;
                            row[dst + 2] = 255;
                            row[dst + 3] = 255;
                        }
                        else
                        {
                            // Unknown space: transparent so it blends into the UI surface
                            row[dst] = 241;
                            row[dst + 1] = 245;
                            row[dst + 2] = 249;
                            row[dst + 3] = 0;
                        }
                    }
                    zlib.Write(row, 0, row.Length);
                }
            }
            WriteChunk(output, "IDAT", compressed.ToArray());
        }

        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        WriteBigEndian(output, data.Length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes, 0, 4);
        output.Write(data, 0, data.Length);

        var crcInput = new byte[4 + data.Length];
        Buffer.BlockCopy(typeBytes, 0, crcInput, 0, 4);
        Buffer.BlockCopy(data, 0, crcInput, 4, data.Length);
        var crc = Crc32.HashToUInt32(crcInput);
        WriteBigEndian(output, unchecked((int)crc));
    }

    private static void WriteBigEndian(Stream stream, int value)
    {
        stream.WriteByte((byte)((value >> 24) & 0xFF));
        stream.WriteByte((byte)((value >> 16) & 0xFF));
        stream.WriteByte((byte)((value >> 8) & 0xFF));
        stream.WriteByte((byte)(value & 0xFF));
    }
}

public sealed record StoredMapArtifacts(
    int Width,
    int Height,
    double Resolution,
    double OriginX,
    double OriginY,
    double OriginYaw,
    string StoragePathPgm,
    string StoragePathYaml,
    string StoragePathPreview,
    string ChecksumSha256);
