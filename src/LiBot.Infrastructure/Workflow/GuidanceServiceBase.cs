using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Enums;

namespace LiBot.Infrastructure.Workflow;

/// <summary>Shared execution, event, completion, and step-config helpers for guidance services.</summary>
public abstract class GuidanceServiceBase(
    IGuidanceWorkflowRepository workflowRepository,
    IRobotCommandClient robotCommands)
{
    protected IGuidanceWorkflowRepository WorkflowRepository => workflowRepository;
    protected IRobotCommandClient RobotCommands => robotCommands;
    protected abstract bool TryGetRuntime(string jobId, out string executionMode);
    protected abstract Exception CreateExecutionNotFoundException(string jobId);
    protected abstract Exception CreateRobotUnavailableException(string message, Exception innerException);
    protected abstract Exception CreateWorkflowConfigurationException(string message, Exception? innerException = null);

    protected async Task<JsonElement> SubmitEventCoreAsync(
        string? rawJobId,
        string eventType,
        JsonElement? data,
        CancellationToken cancellationToken)
    {
        try
        {
            var jobId = rawJobId?.Trim();
            if (string.IsNullOrWhiteSpace(jobId) || !TryGetRuntime(jobId, out var executionMode))
                throw CreateExecutionNotFoundException(jobId ?? string.Empty);

            using var response = await robotCommands.SendAsync(executionMode, new
            {
                command = "submit_event",
                job_id = jobId,
                event_type = eventType.Trim().ToUpperInvariant(),
                data
            }, cancellationToken);
            return response.RootElement.Clone();
        }
        catch (RobotCommandException exception)
        {
            throw CreateRobotUnavailableException(exception.Message, exception);
        }
    }

    protected async Task<JsonElement> GetExecutionCoreAsync(string jobId, CancellationToken cancellationToken)
    {
        try
        {
            if (!TryGetRuntime(jobId, out var executionMode))
                throw CreateExecutionNotFoundException(jobId);

            using var response = await robotCommands.SendAsync(
                executionMode,
                new { command = "get_execution", job_id = jobId },
                cancellationToken);
            return response.RootElement.Clone();
        }
        catch (RobotCommandException exception)
        {
            throw CreateRobotUnavailableException(exception.Message, exception);
        }
    }

    protected async Task<bool> CompleteTaskCoreAsync(
        Guid jobId,
        string? status,
        CancellationToken cancellationToken)
    {
        var job = await workflowRepository.GetJobAsync(jobId, cancellationToken);
        if (job is null) return false;
        if (job.StatusCode is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled) return true;

        if (string.Equals(status, "SUCCEEDED", StringComparison.OrdinalIgnoreCase)) job.Complete();
        else job.Fail();
        await workflowRepository.SaveChangesAsync(cancellationToken);
        return true;
    }

    protected static bool IsAccepted(JsonElement response) =>
        response.ValueKind == JsonValueKind.Object &&
        response.TryGetProperty("status", out var status) &&
        status.ValueKind == JsonValueKind.String &&
        string.Equals(status.GetString(), "accepted", StringComparison.OrdinalIgnoreCase);

    protected static string? ReadMessage(JsonElement response) =>
        response.ValueKind == JsonValueKind.Object &&
        response.TryGetProperty("message", out var message) &&
        message.ValueKind == JsonValueKind.String
            ? message.GetString()
            : null;

    protected IReadOnlyDictionary<string, object?> ParseStepConfiguration(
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
                throw CreateWorkflowConfigurationException(
                    $"Step '{taskName}' contains invalid JSON configuration.",
                    exception);
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw CreateWorkflowConfigurationException(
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
}
