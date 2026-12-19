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

        var (width, height, pixels) = ParsePgm(pgmBytes);
        var (resolution, originX, originY, originYaw) = ParseYaml(Encoding.UTF8.GetString(yamlBytes));
        var pngBytes = EncodeGrayscalePng(width, height, pixels);

        await File.WriteAllBytesAsync(pgmPath, pgmBytes, cancellationToken);
        await File.WriteAllBytesAsync(yamlPath, yamlBytes, cancellationToken);
        await File.WriteAllBytesAsync(previewPath, pngBytes, cancellationToken);

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(pgmBytes);
        sha.AppendData(yamlBytes);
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

    private static byte[] EncodeGrayscalePng(int width, int height, byte[] pixels)
    {
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]); // PNG signature

        using (var ihdr = new MemoryStream())
        {
            WriteBigEndian(ihdr, width);
            WriteBigEndian(ihdr, height);
            ihdr.WriteByte(8); // bit depth
            ihdr.WriteByte(0); // grayscale
            ihdr.WriteByte(0); // compression
            ihdr.WriteByte(0); // filter
            ihdr.WriteByte(0); // interlace
            WriteChunk(output, "IHDR", ihdr.ToArray());
        }

        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                var row = new byte[width + 1];
                for (var y = 0; y < height; y++)
                {
                    row[0] = 0; // filter None
                    Buffer.BlockCopy(pixels, y * width, row, 1, width);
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
