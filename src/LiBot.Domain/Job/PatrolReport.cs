using LiBot.Domain.Common;
using LiBot.Domain.Enums;

namespace LiBot.Domain.Job;

public class PatrolReport : Entity
{
    public Guid JobId { get; private set; }
    public string JobName { get; private set; } = string.Empty;
    public string ScopeContext { get; private set; } = "{}";
    public int TotalEndpoints { get; private set; }
    public int CapturedCount { get; private set; }
    public int FailedCount { get; private set; }
    public PatrolReportStatus Status { get; private set; }
    public string? Data { get; private set; }

    private PatrolReport() { }

    public PatrolReport(
        Guid jobId,
        PatrolReportStatus status,
        string? data,
        string? jobName = null,
        int totalEndpoints = 0,
        int capturedCount = 0,
        int failedCount = 0,
        string? scopeContext = null)
    {
        if (jobId == Guid.Empty)
            throw new ArgumentException("Job id is required.", nameof(jobId));
        if (totalEndpoints < 0 || capturedCount < 0 || failedCount < 0)
            throw new ArgumentOutOfRangeException(nameof(totalEndpoints), "Patrol report counts cannot be negative.");

        JobId = jobId;
        JobName = string.IsNullOrWhiteSpace(jobName) ? string.Empty : jobName.Trim();
        ScopeContext = string.IsNullOrWhiteSpace(scopeContext) ? "{}" : scopeContext;
        TotalEndpoints = totalEndpoints;
        CapturedCount = capturedCount;
        FailedCount = failedCount;
        Update(status, data);
    }

    public void SetScopeContext(string? scopeContext)
    {
        ScopeContext = string.IsNullOrWhiteSpace(scopeContext) ? "{}" : scopeContext;
        SetUpdated();
    }

    public void Update(PatrolReportStatus status, string? data)
    {
        if (!Enum.IsDefined(status))
            throw new ArgumentOutOfRangeException(nameof(status));

        Status = status;
        Data = data?.Trim();
        SetUpdated();
    }

    public void UpdateSummary(
        string jobName,
        int totalEndpoints,
        int capturedCount,
        int failedCount,
        PatrolReportStatus status)
    {
        if (totalEndpoints < 0 || capturedCount < 0 || failedCount < 0)
            throw new ArgumentOutOfRangeException(nameof(totalEndpoints));
        if (!Enum.IsDefined(status))
            throw new ArgumentOutOfRangeException(nameof(status));

        JobName = string.IsNullOrWhiteSpace(jobName) ? string.Empty : jobName.Trim();
        TotalEndpoints = totalEndpoints;
        CapturedCount = capturedCount;
        FailedCount = failedCount;
        Status = status;
        SetUpdated();
    }
}
