using LiBot.Domain.Common;

namespace LiBot.Domain.Job;

public class JobStep : Entity
{
    public Guid JobId { get; private set; }
    public Guid WorkflowStepId { get; private set; }
    public int Sequence { get; private set; }
    public string StepType { get; private set; }
    public string Status { get; private set; }
    public string Configuration { get; private set; }

    private JobStep()
    {
        StepType = string.Empty;
        Status = string.Empty;
        Configuration = string.Empty;
    }

    public JobStep(Guid jobId, Guid workflowStepId, int sequence, string stepType, string configuration,
        string status = "Pending")
    {
        if (jobId == Guid.Empty)
            throw new ArgumentException("Job id is required.", nameof(jobId));
        if (workflowStepId == Guid.Empty)
            throw new ArgumentException("Workflow step id is required.", nameof(workflowStepId));
        if (sequence < 0)
            throw new ArgumentOutOfRangeException(nameof(sequence));
        if (string.IsNullOrWhiteSpace(stepType))
            throw new ArgumentException("Step type is required.", nameof(stepType));
        if (string.IsNullOrWhiteSpace(status))
            throw new ArgumentException("Job step status is required.", nameof(status));
        if (string.IsNullOrWhiteSpace(configuration))
            throw new ArgumentException("Job step configuration is required.", nameof(configuration));

        JobId = jobId;
        WorkflowStepId = workflowStepId;
        Sequence = sequence;
        StepType = stepType.Trim();
        Status = status.Trim();
        Configuration = configuration;
    }

    public void UpdateStatus(string status)
    {
        if (string.IsNullOrWhiteSpace(status))
            throw new ArgumentException("Job step status is required.", nameof(status));
        Status = status.Trim();
    }

    public void PrepareForRetry() => Status = "Pending";
}
