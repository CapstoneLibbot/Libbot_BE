using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LiBot.Application.Models;

/// <summary>Creates clean, human-readable object storage keys grouped by workflow, date, and job.</summary>
public static partial class ObjectStorageKey
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public static string PatrolEndpointImage(
        Guid jobId,
        int sequence,
        string? endpointName,
        Guid evidenceId,
        DateTimeOffset observedAtUtc)
    {
        var date = observedAtUtc.ToOffset(VietnamOffset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var seq = Math.Max(1, sequence);
        var slug = Slugify(endpointName);
        return $"patrol/{date}/job-{jobId:D}/{seq:D2}-{slug}_{evidenceId:N}.jpg";
    }

    private static string Slugify(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "point";

        var normalized = value.Trim()
            .Replace('đ', 'd')
            .Replace('Đ', 'D')
            .Normalize(NormalizationForm.FormD);

        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(ch));
        }

        var ascii = NonAlnumRegex().Replace(sb.ToString(), "-").Trim('-');
        if (ascii.Length > 40)
            ascii = ascii[..40].TrimEnd('-');
        return string.IsNullOrWhiteSpace(ascii) ? "point" : ascii;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlnumRegex();
}
