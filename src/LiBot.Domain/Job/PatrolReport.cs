using LiBot.Domain.Common;

namespace LiBot.Domain.Job;

public class PatrolReport : Entity
{
    public Guid JobId { get; private set; }
    public string Status { get; private set; } = "COMPLETED";
    public string? Data { get; private set; }

    private PatrolReport() { }

    public PatrolReport(Guid jobId, string status, string? data)
    {
        var normalizedStatus = status?.Trim().ToUpperInvariant();
        if (jobId == Guid.Empty)
            throw new ArgumentException("Job id is required.", nameof(jobId));
        if (normalizedStatus is not ("COMPLETED" or "PARTIAL" or "FAILED"))
            throw new ArgumentException("Status must be COMPLETED, PARTIAL or FAILED.", nameof(status));

        JobId = jobId;
        Status = normalizedStatus;
        Data = data?.Trim();
    }

    public void UpdateData(string? data) => Data = data?.Trim();
}
