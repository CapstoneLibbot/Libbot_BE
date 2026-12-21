using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Domain.Robot;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

/// <summary>Shared HTTP helpers for interactive guidance controllers.</summary>
public abstract class GuidanceControllerBase : ControllerBase
{
    protected async Task<(IActionResult? Error, Guid RobotId)> ResolveGuidanceRobotAsync(
        IRobotSessionRegistry sessions,
        IJobDataService jobData,
        Guid targetMapId,
        Guid requestedRobotId,
        CancellationToken cancellationToken)
    {
        RobotSessionSnapshot? session;
        if (requestedRobotId != Guid.Empty)
        {
            if (!await jobData.RobotExistsAsync(requestedRobotId, cancellationToken))
                return (NotFound("Robot not found."), Guid.Empty);

            session = sessions.Get(requestedRobotId);
            if (session is null || session.ConnectionState != RobotConnectionStates.Online)
            {
                return (Conflict(new
                {
                    code = GuidanceErrorCodes.FromRuntimeValidation("Robot is offline."),
                    message = "Selected robot is offline."
                }), Guid.Empty);
            }
        }
        else
        {
            session = sessions.GetAll().FirstOrDefault(s =>
                s.ConnectionState == RobotConnectionStates.Online
                && s.LocalizationState == RobotLocalizationStates.Localized
                && s.ReportedActiveMapId == targetMapId);

            if (session is null)
            {
                return (Conflict(new
                {
                    code = GuidanceErrorCodes.NoActiveMap,
                    message = "No online, localized robot is currently active on this map."
                }), Guid.Empty);
            }
        }

        if (session.ReportedActiveMapId is not Guid activeMapId)
        {
            return (Conflict(new
            {
                code = GuidanceErrorCodes.NoActiveMap,
                message = "The robot has no active map. Activate the map containing this destination first."
            }), Guid.Empty);
        }

        if (activeMapId != targetMapId)
        {
            return (Conflict(new
            {
                code = GuidanceErrorCodes.WrongActiveMap,
                message = "The selected destination is not on the robot's active map."
            }), Guid.Empty);
        }

        if (session.LocalizationState != RobotLocalizationStates.Localized)
        {
            return (Conflict(new
            {
                code = GuidanceErrorCodes.FromRuntimeValidation("Robot is not localized."),
                message = "Robot must be LOCALIZED before starting guidance."
            }), Guid.Empty);
        }

        if (!await jobData.MapExistsAsync(activeMapId, cancellationToken))
            return (NotFound("The robot's active map was not found."), Guid.Empty);

        return (null, session.RobotId);
    }

    protected string ResolveBackendBaseUrl(string? requestedBaseUrl, IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(requestedBaseUrl)
            ? requestedBaseUrl.TrimEnd('/')
            : configuration["LiBot:BackendBaseUrl"]?.TrimEnd('/')
                ?? $"{Request.Scheme}://{Request.Host}{Request.PathBase}";

    protected async Task<IActionResult> HandleSubmitEventAsync(
        string? eventType,
        string? jobId,
        Func<Task<JsonElement>> submitAsync)
    {
        if (string.IsNullOrWhiteSpace(eventType)) return BadRequest("eventType is required.");
        if (string.IsNullOrWhiteSpace(jobId)) return BadRequest("jobId is required.");

        return await ExecuteWithGuidanceExceptionHandlingAsync(async () =>
        {
            var response = await submitAsync();
            var status = GetString(response, "status");
            if (string.Equals(status, "accepted", StringComparison.OrdinalIgnoreCase))
                return Accepted(response);

            if (string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
            {
                var code = GetString(response, "code");
                return code is "INVALID_EVENT_DATA" or "INVALID_NAVIGATION_TARGET"
                    ? UnprocessableEntity(response)
                    : Conflict(response);
            }

            return StatusCode(StatusCodes.Status502BadGateway, response);
        });
    }

    protected Task<IActionResult> HandleGetExecutionAsync(Func<Task<JsonElement>> fetchAsync) =>
        ExecuteWithGuidanceExceptionHandlingAsync(async () =>
        {
            var response = await fetchAsync();
            return string.Equals(GetString(response, "status"), "error", StringComparison.OrdinalIgnoreCase)
                ? NotFound(response)
                : Ok(response);
        });

    protected async Task<IActionResult> ExecuteWithGuidanceExceptionHandlingAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception exception)
        {
            var mapped = MapGuidanceException(exception);
            if (mapped is not null)
                return mapped;
            throw;
        }
    }

    protected virtual IActionResult? MapGuidanceException(Exception exception) => null;

    protected abstract string WorkflowConfigurationProblemTitle { get; }

    protected ObjectResult WorkflowConfigurationProblem(string detail) => Problem(
        statusCode: StatusCodes.Status500InternalServerError,
        title: WorkflowConfigurationProblemTitle,
        detail: detail);

    protected IActionResult RobotUnavailableProblem(string detail) => Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable,
        title: "LiBot is unavailable",
        detail: detail);

    protected static string? GetString(JsonElement value, string propertyName) =>
        value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(propertyName, out var property) &&
        property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
}
