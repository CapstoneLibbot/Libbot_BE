using System.Globalization;

namespace LiBot.Application.Models;

/// <summary>Creates stable R2 keys based on the observation date in Vietnam.</summary>
public static class EvidenceObjectKey
{
    public static string ForDate(Guid jobId, Guid evidenceId, DateTimeOffset observedAtUtc)
    {
        var date = observedAtUtc.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return $"evidence/{date}/{jobId:N}_{evidenceId:N}.jpg";
    }

    public static string LegacyPatrol(Guid jobId, Guid evidenceId) => $"patrol/{jobId:N}/{evidenceId:N}.jpg";
}
