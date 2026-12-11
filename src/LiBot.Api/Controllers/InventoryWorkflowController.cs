using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Infrastructure.Workflow;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.RobotOrLibrarian)]
[Route("api/workflow-data/inventory")]
public sealed class InventoryWorkflowController(
    IInventoryWorkflowService inventoryWorkflow,
    IWorkflowDataService workflowData,
    IHttpClientFactory httpClientFactory) : ControllerBase
{
    [HttpPost("actions")]
    public async Task<IActionResult> ExecuteAction(
        InventoryWorkflowActionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.JobId == Guid.Empty || string.IsNullOrWhiteSpace(request.ExecutionMode)
            || string.IsNullOrWhiteSpace(request.Action)
            || request.Payload.ValueKind != System.Text.Json.JsonValueKind.Object
            || string.IsNullOrWhiteSpace(request.IdempotencyKey))
            return BadRequest(new { message = "jobId, execution_mode, action, object payload and idempotencyKey are required." });

        var execution_mode = request.ExecutionMode.Trim().ToLowerInvariant();
        if (execution_mode is not ("real" or "sim"))
            return BadRequest(new { message = "execution_mode must be 'real' or 'sim'." });

        var job = await workflowData.GetJobAsync(request.JobId, cancellationToken);
        var activeSimulation = execution_mode == "sim"
            && SimulationExecutionStore.TryGetRuntime(request.JobId, out var activeRuntime)
            && string.Equals(activeRuntime, "sim", StringComparison.OrdinalIgnoreCase);
        if (job is null && !activeSimulation) return NotFound(new { message = "Job task not found." });
        if (job is not null && !string.Equals(job.ExecutionMode, execution_mode, StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "Runtime does not match the job." });
        if (execution_mode == "sim" && !activeSimulation)
            return Conflict(new { message = "No active in-memory simulation exists for this job execution." });

        try
        {
            var normalizedRequest = request with { ExecutionMode = execution_mode, Action = request.Action.Trim() };
            return Ok(await inventoryWorkflow.ExecuteAsync(normalizedRequest, execution_mode == "sim", cancellationToken));
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
        catch (KeyNotFoundException exception)
        {
            return NotFound(new { message = exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(new { message = exception.Message });
        }
    }

    [HttpGet("reports/{jobId:guid}")]
    public async Task<IActionResult> GetReport(
        Guid jobId,
        [FromQuery(Name = "execution_mode")] string execution_mode = "real",
        CancellationToken cancellationToken = default)
    {
        if (jobId == Guid.Empty || execution_mode is not ("real" or "sim"))
            return BadRequest(new { message = "A valid jobId and execution_mode ('real' or 'sim') are required." });

        var job = await workflowData.GetJobAsync(jobId, cancellationToken);
        var activeSimulation = execution_mode == "sim"
            && SimulationExecutionStore.TryGetRuntime(jobId, out var activeRuntime)
            && string.Equals(activeRuntime, "sim", StringComparison.OrdinalIgnoreCase);
        if (job is null && !activeSimulation) return NotFound(new { message = "Job task not found." });
        if (job is not null && !string.Equals(job.ExecutionMode, execution_mode, StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "Runtime does not match the job." });

        var report = await inventoryWorkflow.GetReportAsync(jobId, execution_mode, cancellationToken);
        return report is null ? NotFound(new { message = "No inventory report exists for this job." }) : Ok(report);
    }

    [HttpPost("reports/{jobId:guid}/accept")]
    public Task<IActionResult> AcceptReport(
        Guid jobId,
        [FromBody] InventoryReportReviewRequest? request,
        CancellationToken cancellationToken = default) =>
        ReviewReportCoreAsync(jobId, accept: true, request?.Note, cancellationToken);

    [HttpPost("reports/{jobId:guid}/reject")]
    public Task<IActionResult> RejectReport(
        Guid jobId,
        [FromBody] InventoryReportReviewRequest? request,
        CancellationToken cancellationToken = default) =>
        ReviewReportCoreAsync(jobId, accept: false, request?.Note, cancellationToken);

    private async Task<IActionResult> ReviewReportCoreAsync(
        Guid jobId,
        bool accept,
        string? note,
        CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
            return BadRequest(new { message = "A valid jobId is required." });

        var reviewedBy = User.Identity?.Name ?? "admin";
        try
        {
            var result = await inventoryWorkflow.ReviewReportAsync(jobId, accept, reviewedBy, note, cancellationToken);
            return Ok(result);
        }
        catch (KeyNotFoundException exception)
        {
            return NotFound(new { message = exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(new { message = exception.Message });
        }
    }

    [HttpPost("inspect-frame")]
    public async Task<IActionResult> InspectFrame(
        [FromBody] InventoryInspectFrameRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.ImageBase64))
            return BadRequest(new { message = "image_base64 is required." });

        try
        {
            var client = httpClientFactory.CreateClient("InventoryVision");
            using var response = await client.PostAsJsonAsync(
                "inspect",
                new { image_base64 = request.ImageBase64, with_overlay = request.WithOverlay },
                cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return StatusCode((int)response.StatusCode,
                    new { message = string.IsNullOrWhiteSpace(body) ? "Inventory vision sidecar failed." : body });
            }

            using var document = JsonDocument.Parse(body);
            return Ok(document.RootElement.Clone());
        }
        catch (HttpRequestException exception)
        {
            return StatusCode(503, new { message = $"Inventory vision sidecar unavailable: {exception.Message}" });
        }
        catch (TaskCanceledException)
        {
            return StatusCode(504, new { message = "Inventory vision inspection timed out." });
        }
    }

    public sealed record InventoryReportReviewRequest(string? Note);

    public sealed record InventoryInspectFrameRequest(
        [property: JsonPropertyName("image_base64")] string ImageBase64,
        [property: JsonPropertyName("with_overlay")] bool WithOverlay = false);
}
