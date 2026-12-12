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
    IRobotTaskRepository robotTasks,
    IWorkflowDocumentService workflowDocuments,
    IJobDataService jobData) : IBookGuidanceService
{
    public Task<bool> IsSimulationTaskAsync(Guid jobId, CancellationToken cancellationToken) =>
        robotTasks.IsSimulationTaskAsync(jobId, cancellationToken);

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

    public Task<BookGuidanceDetail?> GetBookAsync(
        Guid bookId,
        CancellationToken cancellationToken)
        => books.GetBookAsync(bookId, cancellationToken);

    public Task<BookCopyStartTarget?> GetCopyStartTargetAsync(
        Guid bookId,
        Guid bookItemId,
        CancellationToken cancellationToken)
        => books.GetCopyStartTargetAsync(bookId, bookItemId, cancellationToken);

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
        var activeWorkflows = await workflowRepository.GetActiveWorkflowsAsync(BookGuidanceWorkflow.Code, cancellationToken);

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
        var execution_mode = string.IsNullOrWhiteSpace(request.ExecutionMode)
            ? "sim"
            : request.ExecutionMode.Trim().ToLowerInvariant();
        RobotWorkflowDocument workflowDocument;
        try
        {
            workflowDocument = await workflowDocuments.BuildRobotDocumentAsync(loadedWorkflow.Id, execution_mode, cancellationToken)
                ?? throw new BookGuidanceWorkflowConfigurationException("The active book guidance workflow was not found.");
        }
        catch (InvalidWorkflowDefinitionException exception)
        {
            throw new BookGuidanceWorkflowConfigurationException(exception.Message, exception);
        }
        var preparedTarget = await ResolveBookGuidanceTargetAsync(request, cancellationToken);
        if (preparedTarget is not { } resolved)
            throw new BookGuidanceWorkflowConfigurationException("The selected book has no valid navigation endpoint.");
        workflowDocument = GuidanceWireDocument.Prepare(workflowDocument,
            resolved.Endpoint.X, resolved.Endpoint.Y, resolved.Endpoint.Theta);
        var jobTask = new JobTask(job.Id, loadedWorkflow.PrimaryTaskId, loadedWorkflow.PrimaryTaskSequence,
            loadedWorkflow.PrimaryTaskName, execution_mode);
        jobTask.Start();
        jobTask.MarkDispatched();
        jobTask.UpdateExecutionState(JsonSerializer.Serialize(new
        {
            jobId = job.Id,
            execution_mode,
            status = "ACCEPTED",
            updatedAt = DateTime.UtcNow
        }));
        var contextValues = new Dictionary<string, object?>
        {
            ["query"] = queryText,
            ["book_id"] = request.BookId?.ToString(),
            ["book_item_id"] = request.BookItemId?.ToString(),
            ["endpoint_id"] = request.EndpointId?.ToString(),
            ["execution_mode"] = execution_mode,
            ["backend_base_url"] = backendBaseUrl,
            ["workflow_type"] = BookGuidanceWorkflow.Code
        };
        var initialContext = JsonSerializer.Serialize(contextValues);
        await workflowRepository.CreateExecutionAsync(job, jobTask, workflowDocument, initialContext, cancellationToken);
        var persistedWorkflow = await jobData.GetRobotWorkflowDocumentAsync(job.Id, cancellationToken)
            ?? throw new BookGuidanceWorkflowConfigurationException("The job step configuration could not be loaded.");

        var workflowRequest = new GuidanceStartRequest("start_workflow", job.Id.ToString(), backendBaseUrl, persistedWorkflow.Steps);

        try
        {
            using var response = await robotCommands.SendAsync(execution_mode, workflowRequest, cancellationToken);
            var body = response.RootElement.Clone();
            var isAccepted = IsAccepted(body);
            if (!isAccepted)
            {
                job.Fail();
                jobTask.UpdateExecutionState(JsonSerializer.Serialize(new
                {
                    jobId = job.Id,
                    execution_mode,
                    status = "FAILED",
                    error = ReadMessage(body),
                    updatedAt = DateTime.UtcNow
                }));
                await workflowRepository.SaveChangesAsync(cancellationToken);
            }
            else
            {
                runtimeRegistry.Register(job.Id.ToString(), execution_mode);
            }

            return new BookGuidanceStartResult(job.Id, loadedWorkflow, body, isAccepted);
        }
        catch (RobotCommandException exception)
        {
            job.Fail();
            jobTask.UpdateExecutionState(JsonSerializer.Serialize(new
            {
                jobId = job.Id,
                execution_mode,
                status = "FAILED",
                error = exception.Message,
                updatedAt = DateTime.UtcNow
            }));
            await workflowRepository.SaveChangesAsync(cancellationToken);
            throw new BookGuidanceRobotUnavailableException(exception.Message, exception);
        }
    }

    public async Task<JsonElement> SubmitEventAsync(
        BookGuidanceEventRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var jobId = request.JobId?.Trim();
            if (string.IsNullOrWhiteSpace(jobId)
                || !runtimeRegistry.TryGetRuntime(jobId, out var execution_mode))
            {
                throw new BookGuidanceExecutionNotFoundException(jobId ?? "");
            }

            using var response = await robotCommands.SendAsync(execution_mode, new
            {
                command = "submit_event",
                job_id = jobId,
                event_type = request.EventType.Trim().ToUpperInvariant(),
                data = request.Data
            }, cancellationToken);
            return response.RootElement.Clone();
        }
        catch (RobotCommandException exception)
        {
            throw new BookGuidanceRobotUnavailableException(exception.Message, exception);
        }
    }

    public async Task<JsonElement> GetExecutionAsync(
        string jobId,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!runtimeRegistry.TryGetRuntime(jobId, out var execution_mode))
                throw new BookGuidanceExecutionNotFoundException(jobId);

            using var response = await robotCommands.SendAsync(
                execution_mode,
                new { command = "get_execution", job_id = jobId },
                cancellationToken);
            return response.RootElement.Clone();
        }
        catch (RobotCommandException exception)
        {
            throw new BookGuidanceRobotUnavailableException(exception.Message, exception);
        }
    }

    public async Task<bool> CompleteTaskAsync(
        Guid jobId,
        CompleteBookGuidanceRequest request,
        CancellationToken cancellationToken)
    {
        var job = await workflowRepository.GetJobAsync(jobId, cancellationToken);
        if (job is null) return false;
        if (job.StatusCode is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled) return true;

        if (string.Equals(request.Status, "SUCCEEDED", StringComparison.OrdinalIgnoreCase)) job.Complete();
        else job.Fail();
        await workflowRepository.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static bool IsAccepted(JsonElement response) =>
        response.ValueKind == JsonValueKind.Object &&
        response.TryGetProperty("status", out var status) &&
        status.ValueKind == JsonValueKind.String &&
        string.Equals(status.GetString(), "accepted", StringComparison.OrdinalIgnoreCase);

    private static string? ReadMessage(JsonElement response) =>
        response.ValueKind == JsonValueKind.Object &&
        response.TryGetProperty("message", out var message) &&
        message.ValueKind == JsonValueKind.String
            ? message.GetString()
            : null;

    private static IReadOnlyDictionary<string, object?> ParseStepConfiguration(
        string? configuration,
        string taskName,
        string stepType)
    {
        var definition = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(configuration))
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(configuration);
            }
            catch (JsonException exception)
            {
                throw new BookGuidanceWorkflowConfigurationException(
                    $"Step '{taskName}' contains invalid JSON configuration.",
                    exception);
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new BookGuidanceWorkflowConfigurationException(
                        $"Step '{taskName}' configuration must be a JSON object.");
                }

                foreach (var property in document.RootElement.EnumerateObject())
                {
                    definition[property.Name] = property.Value.Clone();
                }
            }
        }

        if (!definition.ContainsKey("id")) definition["id"] = taskName;
        if (!definition.ContainsKey("name")) definition["name"] = taskName;
        definition["type"] = stepType;
        return definition;
    }

    private async Task<(NavigationEndpoint Endpoint, string LocationLabel, string BookTitle)?> ResolveBookGuidanceTargetAsync(
        StartBookGuidanceRequest request,
        CancellationToken cancellationToken)
    {
        if (request.BookId is not { } bookId) return null;

        if (request.BookItemId is { } bookItemId)
        {
            var copyTarget = await books.GetCopyStartTargetAsync(bookId, bookItemId, cancellationToken);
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
