using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Infrastructure.RobotRuntime;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

/// <summary>Shared HTTP helpers for interactive guidance controllers.</summary>
public abstract class GuidanceControllerBase : ControllerBase
{
    protected async Task<(IActionResult? Error, Guid RobotId)> ResolveGuidanceRobotAsync(
        IRobotRuntimeService runtimes,
        IJobDataService jobData,
        string? armLeaseId,
        Guid targetMapId,
        Guid requestedRobotId,
        CancellationToken cancellationToken)
    {
        var runtimeId = RobotRuntimeIds.Default;
        var runtimeError = runtimes.ValidateGuidanceStart(runtimeId, armLeaseId);
        if (runtimeError is not null)
        {
            return (Conflict(new
            {
                code = GuidanceErrorCodes.FromRuntimeValidation(runtimeError),
                message = runtimeError
            }), Guid.Empty);
        }

        var runtime = runtimes.Get(runtimeId);
        if (runtime is null)
            return (BadRequest("The robot runtime was not found."), Guid.Empty);

        if (!Guid.TryParse(runtime.Telemetry?.ActiveMapId, out var activeMapId))
        {
            return (Conflict(new
            {
                code = GuidanceErrorCodes.NoActiveMap,
                message = "The robot has no active map. Start navigation on the map containing this destination first."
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

        if (!await jobData.MapExistsAsync(activeMapId, cancellationToken))
            return (NotFound("The robot's active map was not found."), Guid.Empty);

        var robotId = requestedRobotId;
        if (robotId == Guid.Empty)
        {
            robotId = await jobData.GetOrCreateRobotIdForMapAsync(
                activeMapId, runtime.DisplayName, cancellationToken);
        }
        else if (!await jobData.RobotExistsAsync(robotId, cancellationToken))
        {
            return (NotFound("Robot not found."), Guid.Empty);
        }

        return (null, robotId);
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
