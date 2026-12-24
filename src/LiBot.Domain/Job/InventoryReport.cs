using LiBot.Domain.Common;
using System.Text.Json;
using LiBot.Domain.Enums;

namespace LiBot.Domain.Job;

public class InventoryReport : Entity
{
    public Guid JobId { get; private set; }
    public string ScopeContext { get; private set; }
    public int TotalShelves { get; private set; }
    public int TotalBooksScanned { get; private set; }
    public int TotalAvailable { get; private set; }
    public int TotalMisplaced { get; private set; }
    public int TotalMissing { get; private set; }
    public int TotalTilted { get; private set; }
    public InventoryReportStatus Status { get; private set; }

    private InventoryReport() => ScopeContext = "{}";

    public InventoryReport(Guid jobId, string scopeContext, int totalShelves, int totalBooksScanned,
        int totalAvailable, int totalMisplaced, int totalMissing, string? data = null)
    {
        if (jobId == Guid.Empty)
            throw new ArgumentException("Job id is required.", nameof(jobId));
        if (string.IsNullOrWhiteSpace(scopeContext))
            throw new ArgumentException("Scope context is required.", nameof(scopeContext));
        if (totalShelves < 0 || totalBooksScanned < 0 || totalAvailable < 0 || totalMisplaced < 0 || totalMissing < 0)
            throw new ArgumentOutOfRangeException(nameof(totalShelves), "Report totals cannot be negative.");
        JobId = jobId;
        ScopeContext = scopeContext.Trim();
        TotalShelves = totalShelves;
        TotalBooksScanned = totalBooksScanned;
        TotalAvailable = totalAvailable;
        TotalMisplaced = totalMisplaced;
        TotalMissing = totalMissing;
        Status = InventoryReportStatus.Process;
        if (!string.IsNullOrWhiteSpace(data))
        {
            try
            {
                using var document = JsonDocument.Parse(data);
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("totalLeaningBookDetections", out var total)
                    && total.ValueKind == JsonValueKind.Number
                    && total.TryGetInt32(out var count) && count >= 0)
                    TotalTilted = count;
            }
            catch (JsonException) { }
        }
    }

    public void UpdateJobStatus(string jobStatus, bool scopeComplete = true)
    {
        if (jobStatus.Equals("Failed", StringComparison.OrdinalIgnoreCase))
            Status = InventoryReportStatus.PartiallyCompleted;
        else if (jobStatus.Equals("Cancelled", StringComparison.OrdinalIgnoreCase))
            Status = InventoryReportStatus.PartiallyCompleted;
        else if (jobStatus.Equals("Completed", StringComparison.OrdinalIgnoreCase))
        {
            Status = scopeComplete ? InventoryReportStatus.Complete : InventoryReportStatus.PartiallyCompleted;
        }
        else if (jobStatus.Equals("Running", StringComparison.OrdinalIgnoreCase)
                 || jobStatus.Equals("Pending", StringComparison.OrdinalIgnoreCase))
            Status = InventoryReportStatus.Process;
    }

    public void UpdateSummary(int totalShelves, int totalBooksScanned, int totalAvailable,
        int totalMisplaced, int totalMissing, string? data = null)
    {
        if (totalShelves < 0 || totalBooksScanned < 0 || totalAvailable < 0 || totalMisplaced < 0 || totalMissing < 0)
            throw new ArgumentOutOfRangeException(nameof(totalShelves));
        TotalShelves = totalShelves;
        TotalBooksScanned = totalBooksScanned;
        TotalAvailable = totalAvailable;
        TotalMisplaced = totalMisplaced;
        TotalMissing = totalMissing;
        if (!string.IsNullOrWhiteSpace(data))
        {
            using var document = JsonDocument.Parse(data);
            TotalTilted = document.RootElement.TryGetProperty("totalLeaningBookDetections", out var value)
                && value.TryGetInt32(out var count) ? count : 0;
        }
    }
}

