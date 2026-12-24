using LiBot.Domain.Common;
using LiBot.Domain.Enums;

namespace LiBot.Domain.Job;

/// <summary>Per-endpoint execution &amp; captured R2 image record for a patrol report.</summary>
public sealed class PatrolReportDetail : Entity
{
    public Guid ReportId { get; private set; }
    public Guid EndpointId { get; private set; }
    public string EndpointName { get; private set; } = string.Empty;
    public PatrolReportDetailStatus Status { get; private set; } = PatrolReportDetailStatus.Pending;
    public string? FailureReason { get; private set; }
    public string? ImageUrl { get; private set; }
    public DateTime? CapturedAtUtc { get; private set; }

    private PatrolReportDetail() { }

    public PatrolReportDetail(Guid reportId, Guid endpointId, string endpointName)
    {
        if (reportId == Guid.Empty)
            throw new ArgumentException("Report id is required.", nameof(reportId));
        if (endpointId == Guid.Empty)
            throw new ArgumentException("Endpoint id is required.", nameof(endpointId));

        ReportId = reportId;
        EndpointId = endpointId;
        EndpointName = string.IsNullOrWhiteSpace(endpointName) ? "Point" : endpointName.Trim();
        Status = PatrolReportDetailStatus.Pending;
    }

    public void MarkCaptured(string imageUrl, DateTime capturedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            throw new ArgumentException("Image URL is required.", nameof(imageUrl));

        Status = PatrolReportDetailStatus.Captured;
        ImageUrl = imageUrl.Trim();
        FailureReason = null;
        CapturedAtUtc = capturedAtUtc == default ? DateTime.UtcNow : capturedAtUtc;
        SetUpdated();
    }

    public void MarkFailed(string reason)
    {
        Status = PatrolReportDetailStatus.Failed;
        FailureReason = string.IsNullOrWhiteSpace(reason) ? "Patrol step failed." : reason.Trim();
        SetUpdated();
    }

    public void MarkSkipped(string? reason = null)
    {
        Status = PatrolReportDetailStatus.Skipped;
        FailureReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        SetUpdated();
    }
}
