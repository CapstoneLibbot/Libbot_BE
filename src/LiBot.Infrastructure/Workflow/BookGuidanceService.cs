using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Workflow.BookGuidance;
using LiBot.Application.Models;
using LiBot.Application.Services.Workflow;
using LiBot.Application.Workflow;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;

namespace LiBot.Infrastructure.Workflow;

public sealed class BookGuidanceService(
    IBookGuidanceRepository books,
    IGuidanceWorkflowRepository workflowRepository,
    IRobotCommandClient robotCommands,
    BookGuidanceRuntimeRegistry runtimeRegistry,
    IWorkflowDocumentService workflowDocuments,
    IJobDataService jobData)
    : GuidanceServiceBase(workflowRepository, robotCommands), IBookGuidanceService
{
    protected override bool TryGetRuntime(string jobId, out string executionMode) =>
        runtimeRegistry.TryGetRuntime(jobId, out executionMode);

    protected override Exception CreateExecutionNotFoundException(string jobId) =>
        new BookGuidanceExecutionNotFoundException(jobId);

    protected override Exception CreateRobotUnavailableException(string message, Exception innerException) =>
        new BookGuidanceRobotUnavailableException(message, innerException);

    protected override Exception CreateWorkflowConfigurationException(string message, Exception? innerException = null) =>
        innerException is null
            ? new BookGuidanceWorkflowConfigurationException(message)
            : new BookGuidanceWorkflowConfigurationException(message, innerException);

    public async Task<BookSearchResponse> SearchAsync(
        string? query,
        string? category,
        string matchMode,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var exact = string.Equals(matchMode, "EXACT", StringComparison.OrdinalIgnoreCase);
        return await books.SearchAsync(query, category, exact, page, pageSize, cancellationToken);
    }

    public Task<BookSearchResponse> SearchTitlesAsync(
        string query,
        int page,
        int pageSize,
        CancellationToken cancellationToken) =>
        books.SearchTitlesAsync(query, page, pageSize, cancellationToken);

    public Task<DispatchBooksPageResponse> GetDispatchBooksAsync(
        Guid mapId,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken) =>
        books.GetDispatchBooksAsync(mapId, search, page, pageSize, cancellationToken);

    public Task<BookGuidanceDetail?> GetBookAsync(
        Guid bookId,
        CancellationToken cancellationToken)
        => books.GetBookAsync(bookId, cancellationToken);

    public Task<BookCopyStartTarget?> GetCopyStartTargetAsync(
        Guid bookId,
        Guid bookItemId,
        CancellationToken cancellationToken,
        Guid? preferredMapId = null)
        => books.GetCopyStartTargetAsync(bookId, bookItemId, cancellationToken, preferredMapId);

    public Task<FeedbackResponse?> SaveFeedbackAsync(
        FeedbackRequest request,
        CancellationToken cancellationToken)
        => books.SaveFeedbackAsync(request, cancellationToken);

    public Task<IReadOnlyList<FeedbackResponse>> GetFeedbackAsync(Guid? jobId, CancellationToken cancellationToken) =>
        books.GetFeedbackAsync(jobId, cancellationToken);

    public Task<FeedbackResponse?> GetFeedbackByIdAsync(Guid feedbackId, CancellationToken cancellationToken) =>
        books.GetFeedbackByIdAsync(feedbackId, cancellationToken);

    public Task<FeedbackResponse?> UpdateFeedbackAsync(Guid feedbackId, FeedbackUpdateRequest request, CancellationToken cancellationToken) =>
        books.UpdateFeedbackAsync(feedbackId, request, cancellationToken);

    public Task<bool> DeleteFeedbackAsync(Guid feedbackId, CancellationToken cancellationToken) =>
        books.DeleteFeedbackAsync(feedbackId, cancellationToken);

    public async Task<BookGuidanceLoadedWorkflow?> LoadWorkflowAsync(CancellationToken cancellationToken)
    {
        var activeWorkflows = await WorkflowRepository.GetActiveWorkflowsAsync(BookGuidanceWorkflow.Code, cancellationToken);

        if (activeWorkflows.Count > 1)
        {
            throw new BookGuidanceWorkflowConfigurationException(
                $"More than one active workflow has type '{BookGuidanceWorkflow.Code}'.");
        }

        var workflow = activeWorkflows.SingleOrDefault();
        if (workflow is null) return null;

        if (workflow.Tasks.Count == 0)
        {
            throw new BookGuidanceWorkflowConfigurationException(
                $"Workflow '{workflow.Id}' does not contain any tasks.");
        }

        if (workflow.Tasks.Select(item => item.SequenceNumber).Distinct().Count() != workflow.Tasks.Count)
        {
            throw new BookGuidanceWorkflowConfigurationException(
                $"Workflow '{workflow.Id}' contains duplicate task sequence numbers.");
        }

        var steps = new List<IReadOnlyDictionary<string, object?>>(workflow.Tasks.Count);
        foreach (var task in workflow.Tasks)
        {
            if (task.Steps.Count == 0)
            {
                throw new BookGuidanceWorkflowConfigurationException(
                    $"Workflow task '{task.Name}' ({task.Id}) does not contain a step.");
            }

            foreach (var taskStep in task.Steps.OrderBy(item => item.SequenceNumber))
            {
                var stepName = task.Steps.Count == 1 ? task.Name : $"{task.Name} {taskStep.SequenceNumber}";
                var definition = ParseStepConfiguration(taskStep.Configuration, stepName, taskStep.StepType);
                steps.Add(definition);
            }
        }

        var primaryTask = workflow.Tasks.OrderBy(item => item.SequenceNumber).First();
        return new BookGuidanceLoadedWorkflow(workflow.Id, primaryTask.Id, primaryTask.SequenceNumber,
            primaryTask.Name, workflow.Type, workflow.Name, steps);
    }

    public async Task<BookGuidanceStartResult> StartAsync(
        StartBookGuidanceRequest request,
        string backendBaseUrl,
        CancellationToken cancellationToken)
    {
        var loadedWorkflow = await LoadWorkflowAsync(cancellationToken);
        if (loadedWorkflow is null)
        {
            return new BookGuidanceStartResult(Guid.Empty, null, default, false);
        }

        var queryText = request.Query?.Trim() ?? string.Empty;
        var job = new Job("Search & Guide to Book", $"Reader search: {(string.IsNullOrEmpty(queryText) ? "Guidance" : queryText)}",
            request.RobotId, loadedWorkflow.Id);
        job.Start();
        var runtimeId = request.RobotId.ToString("D");
        RobotWorkflowDocument workflowDocument;
        try
        {
            workflowDocument = await workflowDocuments.BuildRobotDocumentAsync(loadedWorkflow.Id, cancellationToken)
                ?? throw new BookGuidanceWorkflowConfigurationException("The active book guidance workflow was not found.");
        }
        catch (InvalidWorkflowDefinitionException exception)
        {
            throw new BookGuidanceWorkflowConfigurationException(exception.Message, exception);
        }
        var preparedTarget = await ResolveBookGuidanceTargetAsync(request, cancellationToken);
        if (preparedTarget is not { } resolved)
            throw new BookGuidanceWorkflowConfigurationException("The selected book has no valid navigation endpoint.");
        workflowDocument = GuidanceWireDocument.Prepare(
            workflowDocument,
            resolved.Endpoint.X,
            resolved.Endpoint.Y,
            resolved.Endpoint.Theta,
            endpointId: resolved.Endpoint.EndpointId,
            endpointName: resolved.LocationLabel,
            bookTitle: resolved.BookTitle,
            shelfName: resolved.LocationLabel);
        var jobTask = new JobTask(job.Id, loadedWorkflow.PrimaryTaskId, loadedWorkflow.PrimaryTaskSequence,
            loadedWorkflow.PrimaryTaskName);
        jobTask.Start();
        jobTask.MarkDispatched();
        jobTask.UpdateExecutionState(JsonSerializer.Serialize(new
        {
            jobId = job.Id,
            status = "ACCEPTED",
            updatedAt = DateTime.UtcNow
        }));
        var contextValues = new Dictionary<string, object?>
        {
            ["query"] = queryText,
            ["book_id"] = request.BookId?.ToString(),
            ["book_item_id"] = request.BookItemId?.ToString(),
            ["endpoint_id"] = request.EndpointId?.ToString(),
            ["backend_base_url"] = backendBaseUrl,
            ["workflow_type"] = BookGuidanceWorkflow.Code
        };
        var initialContext = JsonSerializer.Serialize(contextValues);
        await WorkflowRepository.CreateExecutionAsync(job, jobTask, workflowDocument, initialContext, cancellationToken);
        var persistedWorkflow = await jobData.GetRobotWorkflowDocumentAsync(job.Id, cancellationToken)
            ?? throw new BookGuidanceWorkflowConfigurationException("The job step configuration could not be loaded.");

        var workflowRequest = new GuidanceStartRequest("start_workflow", job.Id.ToString(), backendBaseUrl, persistedWorkflow.Steps);

        try
        {
            using var response = await RobotCommands.SendAsync(runtimeId, workflowRequest, cancellationToken);
            var body = response.RootElement.Clone();
            var isAccepted = IsAccepted(body);
            if (!isAccepted)
            {
                job.Fail();
                jobTask.UpdateExecutionState(JsonSerializer.Serialize(new
                {
                    jobId = job.Id,
                    status = "FAILED",
                    error = ReadMessage(body),
                    updatedAt = DateTime.UtcNow
                }));
                await WorkflowRepository.SaveChangesAsync(cancellationToken);
            }
            else
            {
                runtimeRegistry.Register(job.Id.ToString(), runtimeId);
            }

            return new BookGuidanceStartResult(job.Id, loadedWorkflow, body, isAccepted);
        }
        catch (RobotCommandException exception)
        {
            job.Fail();
            jobTask.UpdateExecutionState(JsonSerializer.Serialize(new
            {
                jobId = job.Id,
                status = "FAILED",
                error = exception.Message,
                updatedAt = DateTime.UtcNow
            }));
            await WorkflowRepository.SaveChangesAsync(cancellationToken);
            throw new BookGuidanceRobotUnavailableException(exception.Message, exception);
        }
    }

    public Task<JsonElement> SubmitEventAsync(
        BookGuidanceEventRequest request,
        CancellationToken cancellationToken) =>
        SubmitEventCoreAsync(request.JobId, request.EventType, request.Data, cancellationToken);

    public Task<JsonElement> GetExecutionAsync(
        string jobId,
        CancellationToken cancellationToken) =>
        GetExecutionCoreAsync(jobId, cancellationToken);

    public Task<bool> CompleteTaskAsync(
        Guid jobId,
        CompleteBookGuidanceRequest request,
        CancellationToken cancellationToken) =>
        CompleteTaskCoreAsync(jobId, request.Status, cancellationToken);

    private async Task<(NavigationEndpoint Endpoint, string LocationLabel, string BookTitle)?> ResolveBookGuidanceTargetAsync(
        StartBookGuidanceRequest request,
        CancellationToken cancellationToken)
    {
        if (request.BookId is not { } bookId) return null;

        if (request.BookItemId is { } bookItemId)
        {
            var copyTarget = await books.GetCopyStartTargetAsync(
                bookId, bookItemId, cancellationToken, preferredEndpointId: request.EndpointId);
            if (copyTarget?.Endpoint is { } copyEndpoint
                && double.IsFinite(copyEndpoint.X) && double.IsFinite(copyEndpoint.Y) && double.IsFinite(copyEndpoint.Theta))
            {
                return (copyEndpoint, copyEndpoint.Name, copyTarget.BookTitle);
            }
            return null;
        }

        var book = await books.GetBookAsync(bookId, cancellationToken);
        if (book is null) return null;

        var matchedItem = request.EndpointId.HasValue
            ? book.BookItems.FirstOrDefault(item => item.Location?.Endpoint?.EndpointId == request.EndpointId.Value)
            : book.BookItems.FirstOrDefault(item =>
                string.Equals(item.Status, nameof(BookItemStatus.Available), StringComparison.OrdinalIgnoreCase)
                && item.Location?.Endpoint is not null);

        var endpoint = matchedItem?.Location?.Endpoint;
        if (endpoint is null || !double.IsFinite(endpoint.X) || !double.IsFinite(endpoint.Y) || !double.IsFinite(endpoint.Theta))
            return null;

        var locationLabel = !string.IsNullOrWhiteSpace(matchedItem?.Location?.ShelfName)
            ? matchedItem.Location.ShelfName
            : endpoint.Name;
        return (endpoint, locationLabel, book.Title);
    }

}
