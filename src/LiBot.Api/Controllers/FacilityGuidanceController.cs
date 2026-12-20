using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Workflow.FacilityGuidance;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

/// <summary>Tìm địa điểm trong thư viện và cung cấp luồng robot hướng dẫn người dùng đến đó.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.LibraryRead)]
[Route("api/facility-guidance")]
public sealed class FacilityGuidanceController(
    IFacilityGuidanceService service,
    IJobDataService jobData,
    IRobotRuntimeService runtimes,
    IConfiguration configuration) : GuidanceControllerBase
{
    /// <summary>Tìm khu vực hoặc địa điểm theo tên (tùy chọn lọc theo mapId).</summary>
    [HttpGet("search")]
    [AllowAnonymous]
    public async Task<ActionResult<FacilitySearchResponse>> Search(
        [FromQuery] string? query = null,
        [FromQuery] string matchMode = "FUZZY",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] Guid? mapId = null,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(matchMode, "FUZZY", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(matchMode, "EXACT", StringComparison.OrdinalIgnoreCase))
            return BadRequest("matchMode must be FUZZY or EXACT.");
        if (page < 1) return BadRequest("page must be at least 1.");
        if (pageSize is < 1 or > 100) return BadRequest("pageSize must be between 1 and 100.");
        if ((long)(page - 1) * pageSize > int.MaxValue) return BadRequest("page is too large.");

        return Ok(await service.SearchAsync(query, matchMode, page, pageSize, cancellationToken, mapId));
    }

    /// <summary>Lấy toàn bộ facility đang hoạt động cùng vị trí điều hướng.</summary>
    [HttpGet("facilities")]
    public async Task<ActionResult<IReadOnlyList<FacilityGuidanceDetail>>> GetAllFacilities(
        CancellationToken cancellationToken) =>
        Ok(await service.GetAllFacilitiesAsync(cancellationToken));

    /// <summary>Lấy vị trí và thông tin điều hướng của một địa điểm.</summary>
    [HttpGet("facilities/{facilityId:guid}")]
    [AllowAnonymous]
    public async Task<ActionResult<FacilityGuidanceDetail>> GetFacility(
        Guid facilityId,
        CancellationToken cancellationToken)
    {
        var facility = await service.GetFacilityAsync(facilityId, cancellationToken);
        return facility is null ? NotFound("Facility not found.") : Ok(facility);
    }

    /// <summary>Lưu đánh giá sau nhiệm vụ hướng dẫn đến địa điểm.</summary>
    [HttpPost("feedback")]
    [AllowAnonymous]
    public async Task<ActionResult<FacilityFeedbackResponse>> SaveFeedback(
        FacilityFeedbackRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Rating is < 1 or > 5) return BadRequest("Rating must be between 1 and 5.");
        var feedback = await service.SaveFeedbackAsync(request, cancellationToken);
        if (feedback is null)
            return NotFound("Task was not found.");

        return CreatedAtAction(nameof(GetFeedbackById), new { feedbackId = feedback.FeedbackId }, feedback);
    }

    [HttpGet("feedback")]
    public async Task<ActionResult<IReadOnlyList<FacilityFeedbackResponse>>> GetFeedback(
        [FromQuery] Guid? jobId, CancellationToken cancellationToken) =>
        Ok(await service.GetFeedbackAsync(jobId, cancellationToken));

    [HttpGet("feedback/{feedbackId:guid}")]
    public async Task<ActionResult<FacilityFeedbackResponse>> GetFeedbackById(Guid feedbackId, CancellationToken cancellationToken)
    {
        var feedback = await service.GetFeedbackByIdAsync(feedbackId, cancellationToken);
        return feedback is null ? NotFound() : Ok(feedback);
    }

    [HttpPut("feedback/{feedbackId:guid}")]
    public async Task<ActionResult<FacilityFeedbackResponse>> UpdateFeedback(
        Guid feedbackId, FeedbackUpdateRequest request, CancellationToken cancellationToken)
    {
        if (request.Rating is < 1 or > 5) return BadRequest("Rating must be between 1 and 5.");
        var feedback = await service.UpdateFeedbackAsync(feedbackId, request, cancellationToken);
        return feedback is null ? NotFound() : Ok(feedback);
    }

    [HttpDelete("feedback/{feedbackId:guid}")]
    public async Task<IActionResult> DeleteFeedback(Guid feedbackId, CancellationToken cancellationToken) =>
        await service.DeleteFeedbackAsync(feedbackId, cancellationToken) ? NoContent() : NotFound();

    /// <summary>Lấy workflow FACILITY_GUIDANCE đang active.</summary>
    [HttpGet("workflow")]
    public async Task<IActionResult> GetWorkflow(CancellationToken cancellationToken)
    {
        FacilityGuidanceLoadedWorkflow? loadedWorkflow;
        try
        {
            loadedWorkflow = await service.LoadWorkflowAsync(cancellationToken);
        }
        catch (FacilityGuidanceWorkflowConfigurationException exception)
        {
            return WorkflowConfigurationProblem(exception.Message);
        }

        if (loadedWorkflow is null)
        {
            return WorkflowConfigurationProblem(
                $"No active workflow with type '{FacilityGuidanceWorkflow.Code}' was found.");
        }

        return Ok(new
        {
            workflowId = loadedWorkflow.Id,
            type = loadedWorkflow.Type,
            name = loadedWorkflow.Name,
            steps = loadedWorkflow.Steps
        });
    }

    /// <summary>Bắt đầu nhiệm vụ robot hướng dẫn đến địa điểm đã tìm được.</summary>
    [HttpPost("start")]
    [AllowAnonymous]
    public async Task<IActionResult> Start(
        StartFacilityGuidanceRequest request,
        CancellationToken cancellationToken)
    {
        if (request.FacilityId is null)
            return BadRequest("facilityId is required.");

        var runtimeId = RobotRuntimeIds.Default;
        var runtime = runtimes.Get(runtimeId);
        if (runtime is null)
            return BadRequest(new { message = $"Robot runtime '{runtimeId}' is not configured." });

        var facility = await service.GetFacilityAsync(request.FacilityId.Value, cancellationToken);
        if (facility is null) return NotFound("Facility not found.");
        var endpoint = facility.Location.Endpoint;
        if (!double.IsFinite(endpoint.X) || !double.IsFinite(endpoint.Y) || !double.IsFinite(endpoint.Theta))
            return UnprocessableEntity(new { code = GuidanceErrorCodes.InvalidEndpoint, message = "Selected facility has no valid navigation endpoint." });

        var (runtimeErrorResult, robotId) = await ResolveGuidanceRobotAsync(
            runtimes, jobData, request.ArmLeaseId, facility.Location.MapId, request.RobotId, cancellationToken);
        if (runtimeErrorResult is not null)
            return runtimeErrorResult;

        var queryName = !string.IsNullOrWhiteSpace(request.Query) ? request.Query.Trim() : facility.Name;
        var baseUrl = ResolveBackendBaseUrl(request.BackendBaseUrl, configuration);

        return await ExecuteWithGuidanceExceptionHandlingAsync(async () =>
        {
            var normalizedRequest = request with { Query = queryName, RobotId = robotId };
            var result = await service.StartAsync(normalizedRequest, baseUrl, cancellationToken);
            if (result.Workflow is null)
            {
                return WorkflowConfigurationProblem(
                    $"No active workflow with type '{FacilityGuidanceWorkflow.Code}' was found.");
            }

            if (!result.IsAccepted)
            {
                var message = GetString(result.Robot, "message") ?? GetString(result.Robot, "error")
                    ?? "Robot runtime did not accept the facility guidance workflow.";
                return UnprocessableEntity(new
                {
                    code = GuidanceErrorCodes.RobotRejected,
                    message,
                    jobId = result.JobId,
                    robot = result.Robot
                });
            }

            return Accepted(new
            {
                jobId = result.JobId,
                workflowId = result.Workflow.Id,
                robot = result.Robot
            });
        });
    }

    /// <summary>Gửi sự kiện tương tác cho lần chạy hướng dẫn địa điểm.</summary>
    [HttpPost("events")]
    [AllowAnonymous]
    public Task<IActionResult> SubmitEvent(
        FacilityGuidanceEventRequest request,
        CancellationToken cancellationToken) =>
        HandleSubmitEventAsync(
            request.EventType,
            request.JobId,
            () => service.SubmitEventAsync(request, cancellationToken));

    /// <summary>Lấy trạng thái lần chạy hướng dẫn địa điểm.</summary>
    [HttpGet("executions/{jobId}")]
    [AllowAnonymous]
    public Task<IActionResult> GetExecution(
        string jobId,
        CancellationToken cancellationToken) =>
        HandleGetExecutionAsync(() => service.GetExecutionAsync(jobId, cancellationToken));

    /// <summary>Đánh dấu Job hướng dẫn địa điểm hoàn thành hoặc thất bại.</summary>
    [HttpPost("jobs/{jobId:guid}/complete")]
    [AllowAnonymous]
    public async Task<IActionResult> CompleteJob(
        Guid jobId,
        CompleteFacilityGuidanceRequest request,
        CancellationToken cancellationToken)
    {
        return await service.CompleteTaskAsync(jobId, request, cancellationToken)
            ? NoContent()
            : NotFound();
    }

    protected override string WorkflowConfigurationProblemTitle =>
        "Facility guidance workflow is not configured correctly";

    protected override IActionResult? MapGuidanceException(Exception exception) => exception switch
    {
        FacilityGuidanceWorkflowConfigurationException configEx => WorkflowConfigurationProblem(configEx.Message),
        FacilityGuidanceRobotUnavailableException unavailableEx => RobotUnavailableProblem(unavailableEx.Message),
        FacilityGuidanceExecutionNotFoundException notFoundEx => NotFound(new { message = notFoundEx.Message }),
        _ => null
    };
}
