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

    private static bool RequiresRobotUi(IReadOnlyList<JsonElement> steps)
    {
        foreach (var step in steps)
        {
            var stepType = step.ValueKind == JsonValueKind.Object
                && step.TryGetProperty("type", out var t)
                && t.ValueKind == JsonValueKind.String
                    ? t.GetString()?.Trim().ToUpperInvariant()
                    : null;
            var parameters = step.ValueKind == JsonValueKind.Object
                && step.TryGetProperty("params", out var nested)
                && nested.ValueKind == JsonValueKind.Object
                    ? nested
                    : step;

            if (stepType == "DISPLAY") return true;
            if (stepType != "WAIT") continue;
            var waitFor = parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("wait_for", out var wf)
                && wf.ValueKind == JsonValueKind.String
                    ? wf.GetString()
                    : null;
            if (!string.Equals(waitFor, "USER_TOUCH", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!parameters.TryGetProperty("show_ui", out var showUi)
                || showUi.ValueKind != JsonValueKind.False)
                return true;
        }
        return false;
    }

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
