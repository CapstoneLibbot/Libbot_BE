using LiBot.Domain.Common;
using LiBot.Domain.Enums;

namespace LiBot.Domain.Job;

public class PatrolReport : Entity
{
    public Guid JobId { get; private set; }
    public PatrolReportStatus Status { get; private set; }
    public string? Data { get; private set; }

    private PatrolReport() { }

    public PatrolReport(Guid jobId, PatrolReportStatus status, string? data)
    {
        if (jobId == Guid.Empty)
            throw new ArgumentException("Job id is required.", nameof(jobId));

        JobId = jobId;
        Update(status, data);
    }

    public void Update(PatrolReportStatus status, string? data)
    {
        if (!Enum.IsDefined(status))
            throw new ArgumentOutOfRangeException(nameof(status));

        Status = status;
        Data = data?.Trim();
        SetUpdated();
    }
}
