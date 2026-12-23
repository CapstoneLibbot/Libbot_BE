using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services.Workflow;
using LiBot.Application.Workflow;
using LiBot.Domain.Enums;
using LiBot.Domain.Workflow;

namespace LiBot.Application.Services;

public sealed class WorkflowManagementService(
    IWorkflowRepository repository,
    IWorkflowDocumentService documents) : IWorkflowManagementService
{
    public IReadOnlyList<WorkflowTemplateResponse> GetTemplates() => documents.GetTemplates();

    public WorkflowTemplateResponse? GetTemplate(string templateId) => documents.GetTemplate(templateId);

    public Task<IReadOnlyList<WorkflowSummaryResponse>> GetAllAsync(CancellationToken cancellationToken) =>
        repository.GetAllSummariesAsync(cancellationToken);

    public async Task<WorkflowListResponse> GetPageAsync(
        int page,
        int pageSize,
        string? search,
        WorkflowStatus? status,
        CancellationToken cancellationToken)
    {
        var (items, totalCount) = await repository.GetPageAsync(page, pageSize, search, status, cancellationToken);
        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);
        return new WorkflowListResponse(items, page, pageSize, totalCount, totalPages);
    }

    public async Task<IReadOnlyList<WorkflowResponse>> GetAllOperationalAsync(CancellationToken cancellationToken) =>
        (await repository.GetAllAsync(cancellationToken)).Select(ToResponse).ToList();

    public async Task<WorkflowResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var aggregate = await repository.GetByIdAsync(id, tracking: false, cancellationToken);
        return aggregate is null ? null : ToResponse(aggregate);
    }

    public async Task<WorkflowOperationResult<WorkflowResponse>> CreateAsync(
        WorkflowWriteRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return Invalid<WorkflowResponse>("Workflow name is required.");
        if (!WorkflowTypeCatalog.TryNormalize(request.Type, out var normalizedType))
            return Invalid<WorkflowResponse>($"Unsupported workflow type '{request.Type}'.");
        if (WorkflowTypeCatalog.IsSystemWorkflow(normalizedType))
            return Invalid<WorkflowResponse>($"System workflow '{normalizedType}' must be created from its built-in template.");

        if (!TryParseStatus(request.Status, out var status))
            return Invalid<WorkflowResponse>("status must be Draft, Active or Inactive.");
        var tasks = GetTasks(request);
        var validationError = documents.ValidateTasksForWorkflowType(normalizedType, tasks);
        if (validationError is not null) return Invalid<WorkflowResponse>(validationError);

        var workflow = new WorkflowDefinition(request.Name, request.Description ?? string.Empty);
        workflow.SetType(normalizedType);
        workflow.SetCode(request.Code);
        workflow.SetStatus(status);
        await repository.CreateAsync(workflow, tasks, cancellationToken);
        var aggregate = await repository.GetByIdAsync(workflow.Id, tracking: false, cancellationToken);
        return Success(ToResponse(aggregate!));
    }

    public async Task<WorkflowOperationResult<WorkflowResponse>> CreateFromTemplateAsync(
        string templateId, WorkflowTemplateCreateRequest? request, CancellationToken cancellationToken)
    {
        var template = documents.GetTemplate(templateId);
        if (template is null) return NotFound<WorkflowResponse>("Workflow template not found.");
        var tasks = template.Steps.Select(step => new WorkflowTaskWriteRequest(
            step.Sequence,
            step.Name,
            step.Name,
            [new WorkflowStepWriteRequest(1, step.Type, step.Name, step.Configuration)])).ToList();
        var validationError = documents.ValidateTasks(tasks);
        if (validationError is not null) return Invalid<WorkflowResponse>(validationError);

        var workflow = new WorkflowDefinition(
            string.IsNullOrWhiteSpace(request?.Name) ? template.Name : request.Name!, template.Description);
        workflow.SetType(template.Type);
        workflow.SetCode(template.Code);
        workflow.SetActive(true);
        await repository.CreateAsync(workflow, tasks, cancellationToken);
        var aggregate = await repository.GetByIdAsync(workflow.Id, tracking: false, cancellationToken);
        return Success(ToResponse(aggregate!));
    }

    public async Task<WorkflowOperationResult<WorkflowResponse>> UpdateAsync(
        Guid id, WorkflowWriteRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return Invalid<WorkflowResponse>("Workflow name is required.");
        var aggregate = await repository.GetByIdAsync(id, tracking: true, cancellationToken);
        if (aggregate is null) return NotFound<WorkflowResponse>();

        var workflow = aggregate.Workflow;
        var requestedType = string.IsNullOrWhiteSpace(request.Type) ? workflow.Type : request.Type;
        if (!WorkflowTypeCatalog.TryNormalize(requestedType, out var normalizedType))
            return Invalid<WorkflowResponse>($"Unsupported workflow type '{request.Type}'.");
        if (!TryParseStatus(request.Status, out var status, workflow.Status))
            return Invalid<WorkflowResponse>("status must be Draft, Active or Inactive.");

        var tasks = GetTasks(request);
        if (WorkflowTypeCatalog.IsSystemWorkflow(workflow.Type))
        {
            if (!string.Equals(workflow.Type, normalizedType, StringComparison.OrdinalIgnoreCase))
                return Invalid<WorkflowResponse>($"Cannot change workflow type of system workflow '{workflow.Type}'.");
            var structureError = documents.ValidateStructurePreserved(aggregate, tasks);
            if (structureError is not null) return Invalid<WorkflowResponse>(structureError);
        }

        var validationError = documents.ValidateTasksForWorkflowType(workflow.Type, tasks);
        if (validationError is not null) return Invalid<WorkflowResponse>(validationError);

        workflow.Update(request.Name, request.Description ?? string.Empty);
        workflow.SetType(normalizedType);
        workflow.SetCode(request.Code);
        workflow.SetStatus(status);
        if (!await repository.UpdateAsync(workflow, tasks, cancellationToken))
            return Conflict<WorkflowResponse>("This workflow has job history and its steps cannot be replaced.");
        var updated = await repository.GetByIdAsync(id, tracking: false, cancellationToken);
        return Success(ToResponse(updated!));
    }

    public async Task<WorkflowOperationResult<WorkflowResponse>> ActivateAsync(
        Guid id, CancellationToken cancellationToken)
    {
        if (!await repository.ActivateAsync(id, cancellationToken))
            return NotFound<WorkflowResponse>();

        var aggregate = await repository.GetByIdAsync(id, tracking: false, cancellationToken);
        return aggregate is null ? NotFound<WorkflowResponse>() : Success(ToResponse(aggregate));
    }
    public async Task<WorkflowOperationResult<WorkflowResponse>> UpdateStatusAsync(
        Guid id, string status, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<WorkflowStatus>(status, true, out var parsedStatus)
            || !Enum.IsDefined(parsedStatus))
            return Invalid<WorkflowResponse>("status must be Draft, Active or Inactive.");
        if (await repository.GetByIdAsync(id, tracking: false, cancellationToken) is null)
            return NotFound<WorkflowResponse>();

        await repository.UpdateStatusAsync(id, parsedStatus, cancellationToken);
        return Success(ToResponse((await repository.GetByIdAsync(id, tracking: false, cancellationToken))!));
    }

    public async Task<WorkflowOperationResult<bool>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await repository.GetByIdAsync(id, tracking: false, cancellationToken) is null)
            return NotFound<bool>();
        if (!await repository.DeleteAsync(id, cancellationToken))
            return Conflict<bool>("This workflow has job history and cannot be deleted.");
        return Success(true);
    }

    private static IReadOnlyList<WorkflowTaskWriteRequest> GetTasks(WorkflowWriteRequest request) =>
        request.Steps is null ? [] : request.Steps.OrderBy(step => step.Sequence)
            .Select(step => new WorkflowTaskWriteRequest(step.Sequence, step.Name ?? step.Type,
                step.Description, [step])).ToList();

    private static WorkflowResponse ToResponse(LiBot.Application.Workflow.WorkflowAggregate aggregate)
    {
        var steps = new List<WorkflowStepResponse>();
        foreach (var task in aggregate.Tasks.OrderBy(item => item.SequenceNumber))
        {
            var taskSteps = aggregate.Steps.TryGetValue(task.Id, out var values)
                ? values.OrderBy(item => item.SequenceNo).ToList()
                : [];
            foreach (var step in taskSteps)
            {
                var configuration = ParseConfiguration(step.Configuration);
                var stepName = ReadStepName(configuration) ?? (taskSteps.Count == 1 ? task.Name : $"{task.Name} {step.SequenceNo}");
                steps.Add(new WorkflowStepResponse(step.Id, step.SequenceNo, step.StepType, stepName,
                    configuration, step.Description));
            }
        }
        var workflow = aggregate.Workflow;
        return new WorkflowResponse(workflow.Id, workflow.Name, workflow.Description, workflow.Type,
            workflow.Code, workflow.Status, steps, workflow.CreateAt);
    }

    private static bool TryParseStatus(WorkflowStatus? value, out WorkflowStatus status,
        WorkflowStatus defaultStatus = WorkflowStatus.Draft)
    {
        status = value ?? defaultStatus;
        return Enum.IsDefined(status);
    }

    private static string? ReadStepName(System.Text.Json.JsonElement? configuration) =>
        configuration is { ValueKind: System.Text.Json.JsonValueKind.Object } value
        && value.TryGetProperty("name", out var name)
        && name.ValueKind == System.Text.Json.JsonValueKind.String
            ? name.GetString()
            : null;

    private static System.Text.Json.JsonElement? ParseConfiguration(string? configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration)) return null;
        try { return System.Text.Json.JsonDocument.Parse(configuration).RootElement.Clone(); }
        catch (System.Text.Json.JsonException) { return System.Text.Json.JsonSerializer.SerializeToElement(configuration); }
    }

    private static WorkflowOperationResult<T> Success<T>(T value) => new(WorkflowOperationStatus.Success, value);
    private static WorkflowOperationResult<T> NotFound<T>(string? message = null) => new(WorkflowOperationStatus.NotFound, Message: message);
    private static WorkflowOperationResult<T> Conflict<T>(string message) => new(WorkflowOperationStatus.Conflict, Message: message);
    private static WorkflowOperationResult<T> Invalid<T>(string message) => new(WorkflowOperationStatus.Invalid, Message: message);
}
