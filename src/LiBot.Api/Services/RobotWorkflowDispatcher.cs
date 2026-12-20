using System.Text.Json;
using LiBot.Api.Services;
using LiBot.Application.Interfaces;
using LiBot.Application.Workflow;

namespace LiBot.Api.Services;

/// <summary>Shared workflow preflight and start_workflow MQTT dispatcher for Manual (JobController) and Voice (LiBotVoiceTools).</summary>
public sealed class RobotWorkflowDispatcher(
    IRobotCommandClient robotCommands,
    IHttpContextAccessor? httpContextAccessor = null)
{
    public sealed record DispatchResult(bool Ok, string? ErrorMessage = null);

    public string ResolveBackendBaseUrl()
    {
        var req = httpContextAccessor?.HttpContext?.Request;
        return req is not null && req.Host.HasValue
            ? $"{req.Scheme}://{req.Host.Value}"
            : string.Empty;
    }

    public async Task<DispatchResult> PreflightAsync(
        string robotId,
        RobotWorkflowDocument document,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await robotCommands.SendAsync(robotId, new
            {
                command = "preflight_workflow",
                require_hardware = true,
                require_robot_ui = RequiresRobotUi(document.Steps),
            }, cancellationToken);

            var payload = response.RootElement;
            if (!HasStatus(payload, "ok"))
                return new DispatchResult(false, ReadMessage(payload) ?? "Robot preflight failed.");
            return new DispatchResult(true);
        }
        catch (RobotCommandException exception)
        {
            return new DispatchResult(false, exception.Message);
        }
    }

    public async Task<DispatchResult> StartWorkflowAsync(
        string robotId,
        Guid jobId,
        RobotWorkflowDocument document,
        string? backendBaseUrl,
        CancellationToken cancellationToken)
    {
        try
        {
            var resolvedUrl = string.IsNullOrWhiteSpace(backendBaseUrl)
                ? ResolveBackendBaseUrl()
                : backendBaseUrl;

            using var response = await robotCommands.SendAsync(robotId, new
            {
                command = "start_workflow",
                job_id = jobId.ToString(),
                backend_base_url = resolvedUrl,
                steps = document.Steps,
            }, cancellationToken);

            var payload = response.RootElement;
            if (!HasStatus(payload, "accepted"))
                return new DispatchResult(false, ReadMessage(payload) ?? "Robot rejected the workflow.");
            return new DispatchResult(true);
        }
        catch (RobotCommandException exception)
        {
            return new DispatchResult(false, exception.Message);
        }
    }

    private static bool RequiresRobotUi(IReadOnlyList<JsonElement> steps) =>
        steps.Any(step =>
            step.TryGetProperty("type", out var typeProp) &&
            string.Equals(typeProp.GetString(), "WAIT_FOR_USER", StringComparison.OrdinalIgnoreCase));

    private static bool HasStatus(JsonElement payload, string expected) =>
        payload.ValueKind == JsonValueKind.Object &&
        payload.TryGetProperty("status", out var prop) &&
        string.Equals(prop.GetString(), expected, StringComparison.OrdinalIgnoreCase);

    private static string? ReadMessage(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object &&
        payload.TryGetProperty("message", out var prop) &&
        prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
}
