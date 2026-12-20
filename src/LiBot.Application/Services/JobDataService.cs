using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Job;
using LiBot.Domain.Workflow;

namespace LiBot.Application.Services;

public sealed class JobDataService(IJobDataRepository repository) : IJobDataService
{
    public Task<(IReadOnlyList<Job> Items, int TotalCount)> GetJobsPageAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken,
        string? status = null,
        Guid? robotId = null,
        Guid? mapId = null,
        string? search = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null) =>
        repository.GetJobsPageAsync(page, pageSize, cancellationToken, status, robotId, mapId, search, fromUtc, toUtc);
    public Task<IReadOnlyList<Guid>> GetRunningJobIdsAsync(CancellationToken cancellationToken) =>
        repository.GetRunningJobIdsAsync(cancellationToken);
    public Task<IReadOnlyList<Job>> GetNonTerminalJobsAsync(CancellationToken cancellationToken) =>
        repository.GetNonTerminalJobsAsync(cancellationToken);
    public Task<Job?> GetJobAsync(Guid id, bool tracking, CancellationToken cancellationToken) => repository.GetJobAsync(id, tracking, cancellationToken);
    public Task<JobTask?> GetTaskAsync(Guid jobId, bool tracking, CancellationToken cancellationToken) => repository.GetTaskAsync(jobId, tracking, cancellationToken);
    public Task<WorkflowDefinition?> GetWorkflowAsync(Guid id, bool tracking, CancellationToken cancellationToken) => repository.GetWorkflowAsync(id, tracking, cancellationToken);
    public Task<bool> JobExistsAsync(Guid id, CancellationToken cancellationToken) => repository.JobExistsAsync(id, cancellationToken);
    public Task<bool> WorkflowExistsAsync(Guid id, CancellationToken cancellationToken) => repository.WorkflowExistsAsync(id, cancellationToken);
    public Task<bool> RobotExistsAsync(Guid id, CancellationToken cancellationToken) => repository.RobotExistsAsync(id, cancellationToken);
    public Task<Guid> GetOrCreateRobotIdForMapAsync(Guid mapId, string robotName,
        CancellationToken cancellationToken) =>
        repository.GetOrCreateRobotIdForMapAsync(mapId, robotName, cancellationToken);
    public Task<string?> GetRobotNameAsync(Guid id, CancellationToken cancellationToken) => repository.GetRobotNameAsync(id, cancellationToken);
    public Task<bool> MapExistsAsync(Guid id, CancellationToken cancellationToken) => repository.MapExistsAsync(id, cancellationToken);
    public Task CreateJobAsync(Job job, RobotWorkflowDocument workflowDocument, string? initialContext,
        CancellationToken cancellationToken) => repository.CreateJobAsync(job, workflowDocument, initialContext, cancellationToken);
    public Task<RobotWorkflowDocument?> GetRobotWorkflowDocumentAsync(Guid jobId, CancellationToken cancellationToken) =>
        repository.GetRobotWorkflowDocumentAsync(jobId, cancellationToken);
    public Task<IReadOnlyList<JobStepWithEventsResponse>> GetJobStepsWithEventsAsync(Guid jobId,
        CancellationToken cancellationToken) => repository.GetJobStepsWithEventsAsync(jobId, cancellationToken);
    public Task<IReadOnlyList<WorkflowStepResponse>> GetWorkflowStepsAsync(Guid workflowId, CancellationToken cancellationToken) => repository.GetWorkflowStepsAsync(workflowId, cancellationToken);
    public Task<string?> GetInitialContextAsync(Guid jobId, CancellationToken cancellationToken) => repository.GetInitialContextAsync(jobId, cancellationToken);
    public Task<JobTask> CreateMissingJobTaskAsync(Guid jobId, Guid workflowId, CancellationToken cancellationToken) =>
        repository.CreateMissingJobTaskAsync(jobId, workflowId, cancellationToken);
    public Task<IReadOnlyList<string?>> GetWorkflowStepEventDataAsync(Guid jobId, CancellationToken cancellationToken) =>
        repository.GetWorkflowStepEventDataAsync(jobId, cancellationToken);
    public Task<bool> RecordWorkflowStepResultAsync(Guid jobId, string stepId, string status, string data,
        CancellationToken cancellationToken) =>
        repository.RecordWorkflowStepResultAsync(jobId, stepId, status, data, cancellationToken);
    public Task MarkWorkflowStepRunningAsync(Guid jobId, string stepId, string? eventData, CancellationToken cancellationToken) =>
        repository.MarkWorkflowStepRunningAsync(jobId, stepId, eventData, cancellationToken);
    public Task<Job?> GetActiveJobForRobotAsync(Guid robotId, Guid excludeJobId, CancellationToken cancellationToken) =>
        repository.GetActiveJobForRobotAsync(robotId, excludeJobId, cancellationToken);
    public Task PrepareJobForRetryAsync(Guid jobId, CancellationToken cancellationToken) =>
        repository.PrepareJobForRetryAsync(jobId, cancellationToken);
    public Task RecordChargingWorkflowCompletedAsync(Guid jobId, CancellationToken cancellationToken) =>
        repository.RecordChargingWorkflowCompletedAsync(jobId, cancellationToken);

    public Task<bool> HasCompletedChargingWorkflowAsync(Guid jobId, CancellationToken cancellationToken) =>
        repository.HasCompletedChargingWorkflowAsync(jobId, cancellationToken);
    public Task SetJobTaskStatusesAsync(Guid jobId, string status, CancellationToken cancellationToken) =>
        repository.SetJobTaskStatusesAsync(jobId, status, cancellationToken);
    public Task AddJobTaskAsync(JobTask task, CancellationToken cancellationToken) => repository.AddJobTaskAsync(task, cancellationToken);
    public Task SaveChangesAsync(CancellationToken cancellationToken) => repository.SaveChangesAsync(cancellationToken);
    public Task DeleteJobAsync(Job job, CancellationToken cancellationToken) => repository.DeleteJobAsync(job, cancellationToken);
}
