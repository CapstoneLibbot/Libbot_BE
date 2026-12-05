using LiBot.Domain.Common;

namespace LiBot.Domain.Workflow;

public class Schedule : Entity
{
    public Guid? CreatedBy { get; private set; }
    public Guid WorkflowId { get; private set; }
    public bool IsActive { get; private set; } = true;
    public string Name { get; private set; }
    public string? Data { get; private set; }
    public string ScheduleType { get; private set; }
    public TimeOnly ScheduleTime { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly? EndDate { get; private set; }
    [System.ComponentModel.DataAnnotations.Schema.Column("LastRunAt")]
    public DateTime? LastRunAtUtc { get; private set; }
    [System.ComponentModel.DataAnnotations.Schema.Column("NextRunAt")]
    public DateTime? NextRunAtUtc { get; private set; }

    private Schedule()
    {
        Name = string.Empty;
        ScheduleType = string.Empty;
    }

    public Schedule(string name, string? data, string scheduleType, TimeOnly scheduleTime, DateOnly startDate,
        DateOnly? endDate = null, Guid? createdBy = null, Guid workflowId = default, bool isActive = true)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Schedule name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(scheduleType))
            throw new ArgumentException("Schedule type is required.", nameof(scheduleType));
        if (workflowId == Guid.Empty)
            throw new ArgumentException("Workflow id is required.", nameof(workflowId));
        if (endDate < startDate)
            throw new ArgumentException("End date cannot precede start date.", nameof(endDate));

        Name = name.Trim();
        Data = data;
        ScheduleType = scheduleType.Trim();
        ScheduleTime = scheduleTime;
        StartDate = startDate;
        EndDate = endDate;
        CreatedBy = createdBy;
        WorkflowId = workflowId;
        IsActive = isActive;
    }

    public void RecordRun(DateTime runAtUtc, DateTime? nextRunAtUtc)
    {
        LastRunAtUtc = runAtUtc;
        NextRunAtUtc = nextRunAtUtc;
    }
}
