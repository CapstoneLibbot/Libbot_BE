using System.Text.Json;
using LiBot.Domain.Common;

namespace LiBot.Domain.Job;

public class JobTask : Entity
{
    public Guid JobId { get; private set; }
    public Guid WorkflowTaskId { get; private set; }
    public int SequenceNo { get; private set; } = 1;
    public string Name { get; private set; }
    public string Status { get; private set; }
    public string? Description { get; private set; }
    public string RuntimeId { get; private set; } = "real";
    public string? ExecutionId { get; private set; }
    public string? ExecutionState { get; private set; }
    public string? InitialContext { get; private set; }
    public DateTime? StartedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }

    private JobTask()
    {
        Name = string.Empty;
        Status = "Pending";
    }

    public JobTask(Guid jobId, Guid workflowTaskId, int sequenceNo, string name, string runtimeId = "real", string status = "Pending")
    {
        if (jobId == Guid.Empty)
            throw new ArgumentException("Job id is required.", nameof(jobId));
        if (workflowTaskId == Guid.Empty)
            throw new ArgumentException("Workflow task id is required.", nameof(workflowTaskId));
        if (sequenceNo < 1)
            throw new ArgumentOutOfRangeException(nameof(sequenceNo));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Job task name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(status))
            throw new ArgumentException("Job task status is required.", nameof(status));
        JobId = jobId;
        WorkflowTaskId = workflowTaskId;
        SequenceNo = sequenceNo;
        Name = name.Trim();
        Status = status.Trim();
        RuntimeId = string.IsNullOrWhiteSpace(runtimeId) ? "real" : runtimeId.Trim().ToLowerInvariant();
    }

    public void SetExecutionId(string executionId)
    {
        if (string.IsNullOrWhiteSpace(executionId))
            throw new ArgumentException("Execution id is required.", nameof(executionId));
        ExecutionId = executionId.Trim();
    }

    public void SetInitialContext(string? initialContext) => InitialContext = initialContext;

    public void PrepareForRetry()
    {
        ExecutionId = null;
        ExecutionState = null;
        StartedAtUtc = null;
        CompletedAtUtc = null;
        Status = "Pending";
    }

    public void UpdateExecutionState(string executionState)
    {
        ExecutionState = executionState;
        try
        {
            using var document = JsonDocument.Parse(executionState);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("status", out var statusElement)
                && statusElement.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(statusElement.GetString()))
            {
                var status = statusElement.GetString()!.Trim().ToUpperInvariant();
                Status = status switch
                {
                    "QUEUED" => "Pending",
                    "ACCEPTED" or "RUNNING" or "WAITING" or "CANCEL_REQUESTED" => "Running",
                    "SUCCEEDED" or "COMPLETED" => "Completed",
                    "FAILED" => "Failed",
                    "CANCELLED" => "Cancelled",
                    _ => status
                };
            }
        }
        catch (JsonException)
        {
            // ExecutionState can also contain non-JSON provider messages.
        }
    }

    public void UpdateStatus(string status)
    {
        if (string.IsNullOrWhiteSpace(status)) throw new ArgumentException("Job task status is required.", nameof(status));
        Status = status.Trim();
    }

    public void AssignWorkflowTask(Guid workflowTaskId, string name)
    {
        if (workflowTaskId == Guid.Empty) throw new ArgumentException("Workflow task id is required.", nameof(workflowTaskId));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Job task name is required.", nameof(name));
        WorkflowTaskId = workflowTaskId;
        Name = name.Trim();
    }

    public void Start(DateTime? startedAtUtc = null)
    {
        if (StartedAtUtc.HasValue)
            throw new InvalidOperationException("Task has already started.");
        StartedAtUtc = startedAtUtc ?? DateTime.UtcNow;
        Status = "Running";
    }

    public void Complete(DateTime? completedAtUtc = null)
    {
        if (!StartedAtUtc.HasValue)
            throw new InvalidOperationException("Task must start before it can complete.");
        if (CompletedAtUtc.HasValue)
            throw new InvalidOperationException("Task has already completed.");
        CompletedAtUtc = completedAtUtc ?? DateTime.UtcNow;
        Status = "Completed";
    }
}
