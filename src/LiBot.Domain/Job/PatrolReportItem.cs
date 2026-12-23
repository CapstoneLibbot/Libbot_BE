using LiBot.Domain.Common;
using LiBot.Domain.Enums;

namespace LiBot.Domain.Job;

/// <summary>Per-endpoint execution & captured R2 image record for a patrol report.</summary>
public sealed class PatrolReportItem : Entity
{
    public Guid ReportId { get; private set; }
    public int Sequence { get; private set; }
    public Guid EndpointId { get; private set; }
    public string EndpointName { get; private set; } = string.Empty;
    public PatrolReportItemStatus Status { get; private set; } = PatrolReportItemStatus.Pending;
    public string? FailureReason { get; private set; }
    public string? ObjectKey { get; private set; }
    public DateTime? CapturedAtUtc { get; private set; }

    private PatrolReportItem() { }

    public PatrolReportItem(Guid reportId, int sequence, Guid endpointId, string endpointName)
    {
        if (reportId == Guid.Empty)
            throw new ArgumentException("Report id is required.", nameof(reportId));
        if (endpointId == Guid.Empty)
            throw new ArgumentException("Endpoint id is required.", nameof(endpointId));
        if (sequence < 1)
            throw new ArgumentOutOfRangeException(nameof(sequence), "Sequence must be >= 1.");

        ReportId = reportId;
        Sequence = sequence;
        EndpointId = endpointId;
        EndpointName = string.IsNullOrWhiteSpace(endpointName) ? "Point" : endpointName.Trim();
        Status = PatrolReportItemStatus.Pending;
    }

    public void MarkCaptured(string objectKey, DateTime capturedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(objectKey))
            throw new ArgumentException("Object key is required.", nameof(objectKey));

        Status = PatrolReportItemStatus.Captured;
        ObjectKey = objectKey.Trim();
        FailureReason = null;
        CapturedAtUtc = capturedAtUtc == default ? DateTime.UtcNow : capturedAtUtc;
        SetUpdated();
    }

    public void MarkFailed(string reason)
    {
        Status = PatrolReportItemStatus.Failed;
        FailureReason = string.IsNullOrWhiteSpace(reason) ? "Patrol step failed." : reason.Trim();
        SetUpdated();
    }

    public void MarkSkipped(string? reason = null)
    {
        Status = PatrolReportItemStatus.Skipped;
        FailureReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        SetUpdated();
    }
}
