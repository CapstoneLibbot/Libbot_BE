using LiBot.Application.Models;
using LiBot.Domain.Job;
using LiBot.Domain.Workflow;

namespace LiBot.Application.Interfaces;

public interface IJobDataRepository
{
    Task<(IReadOnlyList<Job> Items, int TotalCount)> GetJobsPageAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken,
        string? status = null,
        Guid? robotId = null,
        Guid? mapId = null,
        string? search = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null);
    Task<IReadOnlyList<Guid>> GetRunningJobIdsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<Job>> GetNonTerminalJobsAsync(CancellationToken cancellationToken);
    Task<Job?> GetJobAsync(Guid id, bool tracking, CancellationToken cancellationToken);
    Task<JobTask?> GetTaskAsync(Guid jobId, bool tracking, CancellationToken cancellationToken);
    Task<WorkflowDefinition?> GetWorkflowAsync(Guid id, bool tracking, CancellationToken cancellationToken);
    Task<bool> JobExistsAsync(Guid id, CancellationToken cancellationToken);
    Task<bool> WorkflowExistsAsync(Guid id, CancellationToken cancellationToken);
    Task<bool> RobotExistsAsync(Guid id, CancellationToken cancellationToken);
    Task<Guid?> GetRobotIdByMapAsync(Guid mapId, CancellationToken cancellationToken);
    Task<Guid> GetOrCreateRobotIdForMapAsync(Guid mapId, string robotName,
        CancellationToken cancellationToken);
    Task<string?> GetRobotNameAsync(Guid id, CancellationToken cancellationToken);
    Task<bool> MapExistsAsync(Guid id, CancellationToken cancellationToken);
    Task CreateJobAsync(Job job, RobotWorkflowDocument workflowDocument,
        string? initialContext, CancellationToken cancellationToken);
    Task<RobotWorkflowDocument?> GetRobotWorkflowDocumentAsync(Guid jobId, CancellationToken cancellationToken);
    Task<IReadOnlyList<JobStepWithEventsResponse>> GetJobStepsWithEventsAsync(Guid jobId,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<WorkflowStepResponse>> GetWorkflowStepsAsync(Guid workflowId, CancellationToken cancellationToken);
    Task<string?> GetInitialContextAsync(Guid jobId, CancellationToken cancellationToken);
    Task<JobTask> CreateMissingJobTaskAsync(Guid jobId, Guid workflowId,
        CancellationToken cancellationToken);
    Task<Guid?> GetPrimaryWorkflowTaskIdAsync(Guid workflowId, CancellationToken cancellationToken);
    Task<IReadOnlyList<string?>> GetWorkflowStepEventDataAsync(Guid jobId, CancellationToken cancellationToken);
    Task<bool> RecordWorkflowStepResultAsync(Guid jobId, string stepId, string status, string data,
        CancellationToken cancellationToken);
    Task MarkWorkflowStepRunningAsync(Guid jobId, string stepId, string? eventData, CancellationToken cancellationToken);
    Task<Job?> GetActiveJobForRobotAsync(Guid robotId, Guid excludeJobId, CancellationToken cancellationToken);
    Task PrepareJobForRetryAsync(Guid jobId, CancellationToken cancellationToken);
    Task RecordChargingWorkflowCompletedAsync(Guid jobId, CancellationToken cancellationToken);
    Task<bool> HasCompletedChargingWorkflowAsync(Guid jobId, CancellationToken cancellationToken);
    Task SetJobTaskStatusesAsync(Guid jobId, string status, CancellationToken cancellationToken);
    Task AddJobTaskAsync(JobTask task, CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
    Task DeleteJobAsync(Job job, CancellationToken cancellationToken);
}
