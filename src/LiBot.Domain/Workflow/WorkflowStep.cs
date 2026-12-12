using LiBot.Domain.Common;

namespace LiBot.Domain.Workflow;

public class WorkflowStep : Entity
{
    public Guid WorkflowId { get; private set; }
    public string Name { get; private set; }
    public int SequenceNo { get; private set; }
    public string StepType { get; private set; }
    public string Configuration { get; private set; }
    public string? Description { get; private set; }

    private WorkflowStep()
    {
        Name = string.Empty;
        StepType = string.Empty;
        Configuration = string.Empty;
    }

    public WorkflowStep(Guid workflowId, string name, string stepType, string? configuration = null, int sequenceNo = 0,
        string? description = null)
    {
        if (workflowId == Guid.Empty)
            throw new ArgumentException("Workflow id is required.", nameof(workflowId));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Step name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(stepType))
            throw new ArgumentException("Step type is required.", nameof(stepType));

        WorkflowId = workflowId;
        Name = name.Trim();
        SequenceNo = sequenceNo;
        StepType = stepType.Trim();
        Configuration = configuration ?? string.Empty;
        Description = description?.Trim();
    }

    public void Update(string name, string stepType, string? configuration, string? description = null)
    {
        if (string.IsNullOrWhiteSpace(stepType))
            throw new ArgumentException("Step type is required.", nameof(stepType));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Step name is required.", nameof(name));
        Name = name.Trim();
        StepType = stepType.Trim();
        Configuration = configuration ?? string.Empty;
        Description = description?.Trim();
    }
}
