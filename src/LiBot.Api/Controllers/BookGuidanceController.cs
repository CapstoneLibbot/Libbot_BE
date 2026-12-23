using LiBot.Application.Interfaces;
using LiBot.Application.Workflow.BookGuidance;
using LiBot.Domain.Enums;
using LiBot.Infrastructure.Workflow;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

/// <summary>Tìm kiếm sách, xem vị trí bản sách và chạy quy trình hướng dẫn người đọc.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.LibraryRead)]
[Route("api/book-guidance")]
public sealed class BookGuidanceController(
    IBookGuidanceService service,
    IJobDataService jobData,
    IRobotSessionRegistry sessions,
    IEndpointService endpoints,
    IConfiguration configuration) : GuidanceControllerBase
{
    /// <summary>Tìm đầu sách theo tên, ISBN, tác giả hoặc danh mục.</summary>
    [HttpGet("search")]
    [AllowAnonymous]
    public async Task<ActionResult<BookSearchResponse>> Search(
        [FromQuery] string? query = null,
        [FromQuery] string? category = null,
        [FromQuery] string matchMode = "FUZZY",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(matchMode, "FUZZY", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(matchMode, "EXACT", StringComparison.OrdinalIgnoreCase))
            return BadRequest("matchMode must be FUZZY or EXACT.");
        if (page < 1) return BadRequest("page must be at least 1.");
        if (pageSize is < 1 or > 100) return BadRequest("pageSize must be between 1 and 100.");
        if ((long)(page - 1) * pageSize > int.MaxValue) return BadRequest("page is too large.");

        return Ok(await service.SearchAsync(query, category, matchMode, page, pageSize, cancellationToken));
    }

    /// <summary>Danh sách đầu sách còn bản khả dụng để giao nhiệm vụ hướng dẫn trên bản đồ.</summary>
    [HttpGet("dispatch-books")]
    public async Task<ActionResult<DispatchBooksPageResponse>> GetDispatchBooks(
        [FromQuery] Guid mapId,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (mapId == Guid.Empty) return BadRequest("mapId is required.");
        if (page < 1) return BadRequest("page must be at least 1.");
        if (pageSize is < 1 or > 50) return BadRequest("pageSize must be between 1 and 50.");

        return Ok(await service.GetDispatchBooksAsync(mapId, search, page, pageSize, cancellationToken));
    }

    /// <summary>Lấy thông tin sách, các bản sách còn sẵn và vị trí trên kệ.</summary>
    [HttpGet("books/{bookId:guid}")]
    [AllowAnonymous]
    public async Task<ActionResult<BookGuidanceDetail>> GetBook(Guid bookId, CancellationToken cancellationToken)
    {
        var book = await service.GetBookAsync(bookId, cancellationToken);
        return book is null ? NotFound("Book not found.") : Ok(book);
    }

    /// <summary>Lưu đánh giá của người dùng sau một nhiệm vụ hướng dẫn sách.</summary>
    [HttpPost("feedback")]
    [AllowAnonymous]
    public async Task<ActionResult<FeedbackResponse>> SaveFeedback(FeedbackRequest request, CancellationToken cancellationToken)
    {
        if (request.Rating is < 1 or > 5) return BadRequest("Rating must be between 1 and 5.");
        var feedback = await service.SaveFeedbackAsync(request, cancellationToken);
        if (feedback is null)
            return NotFound("Task was not found.");

        return CreatedAtAction(nameof(GetFeedbackById), new { feedbackId = feedback.FeedbackId }, feedback);
    }

    [HttpGet("feedback")]
    public async Task<ActionResult<IReadOnlyList<FeedbackResponse>>> GetFeedback(
        [FromQuery] Guid? jobId, CancellationToken cancellationToken) =>
        Ok(await service.GetFeedbackAsync(jobId, cancellationToken));

    [HttpGet("feedback/{feedbackId:guid}")]
    public async Task<ActionResult<FeedbackResponse>> GetFeedbackById(Guid feedbackId, CancellationToken cancellationToken)
    {
        var feedback = await service.GetFeedbackByIdAsync(feedbackId, cancellationToken);
        return feedback is null ? NotFound() : Ok(feedback);
    }

    [HttpPut("feedback/{feedbackId:guid}")]
    public async Task<ActionResult<FeedbackResponse>> UpdateFeedback(
        Guid feedbackId, FeedbackUpdateRequest request, CancellationToken cancellationToken)
    {
        if (request.Rating is < 1 or > 5) return BadRequest("Rating must be between 1 and 5.");
        var feedback = await service.UpdateFeedbackAsync(feedbackId, request, cancellationToken);
        return feedback is null ? NotFound() : Ok(feedback);
    }

    [HttpDelete("feedback/{feedbackId:guid}")]
    public async Task<IActionResult> DeleteFeedback(Guid feedbackId, CancellationToken cancellationToken) =>
        await service.DeleteFeedbackAsync(feedbackId, cancellationToken) ? NoContent() : NotFound();

    /// <summary>Lấy workflow BOOK_GUIDANCE đang active để hiển thị hoặc kiểm tra cấu hình.</summary>
    [HttpGet("workflow")]
    public async Task<IActionResult> GetWorkflow(CancellationToken cancellationToken)
    {
        BookGuidanceLoadedWorkflow? loadedWorkflow;
        try
        {
            loadedWorkflow = await service.LoadWorkflowAsync(cancellationToken);
        }
        catch (BookGuidanceWorkflowConfigurationException exception)
        {
            return WorkflowConfigurationProblem(exception.Message);
        }

        if (loadedWorkflow is null)
        {
            return WorkflowConfigurationProblem(
                $"No active workflow with type '{BookGuidanceWorkflow.Code}' was found.");
        }

        return Ok(new
        {
            workflowId = loadedWorkflow.Id,
            type = loadedWorkflow.Type,
            name = loadedWorkflow.Name,
            steps = loadedWorkflow.Steps
        });
    }

    /// <summary>Bắt đầu nhiệm vụ robot tìm và hướng dẫn đến bản sách đã chọn.</summary>
    [HttpPost("start")]
    [AllowAnonymous]
    public async Task<IActionResult> Start(StartBookGuidanceRequest request, CancellationToken cancellationToken)
    {

        Guid targetEndpointId;
        Guid targetMapId;
        string queryName;

        if (request.BookId.HasValue && request.BookItemId.HasValue)
        {
            var preferredMapId = request.RobotId != Guid.Empty
                ? sessions.Get(request.RobotId)?.ReportedActiveMapId
                : null;
            var target = await service.GetCopyStartTargetAsync(
                request.BookId.Value,
                request.BookItemId.Value,
                cancellationToken,
                preferredMapId);
            if (target is null) return NotFound("Book not found.");
            if (target.CopyStatus is null) return NotFound("Selected book copy was not found.");
            if (!string.Equals(target.CopyStatus, nameof(BookItemStatus.Available), StringComparison.OrdinalIgnoreCase))
                return Conflict(new { code = GuidanceErrorCodes.CopyUnavailable, message = "Selected book copy is not available." });
            var endpoint = target.Endpoint;
            if (endpoint is null || !double.IsFinite(endpoint.X) || !double.IsFinite(endpoint.Y) || !double.IsFinite(endpoint.Theta))
                return UnprocessableEntity(new { code = GuidanceErrorCodes.InvalidEndpoint, message = "Selected book copy has no valid navigation endpoint." });
            if (request.EndpointId.HasValue && request.EndpointId.Value != endpoint.EndpointId)
                return Conflict(new { code = GuidanceErrorCodes.EndpointMismatch, message = "The selected endpoint does not match the book copy location." });

            targetEndpointId = endpoint.EndpointId;
            targetMapId = endpoint.MapId;
            queryName = !string.IsNullOrWhiteSpace(request.Query) ? request.Query.Trim() : target.BookTitle;
        }
        else if (request.EndpointId.HasValue)
        {
            var ep = await endpoints.GetByIdAsync(request.EndpointId.Value, null, cancellationToken);
            if (ep is null) return NotFound("Endpoint not found.");
            if (!ep.IsActive || !double.IsFinite(ep.PositionX) || !double.IsFinite(ep.PositionY) || !double.IsFinite(ep.Theta))
                return UnprocessableEntity(new { code = GuidanceErrorCodes.InvalidEndpoint, message = "Selected endpoint is not active or has invalid coordinates." });

            targetEndpointId = ep.Id;
            targetMapId = ep.MapId;
            queryName = !string.IsNullOrWhiteSpace(request.Query) ? request.Query.Trim() : ep.Name;
        }
        else
        {
            return BadRequest("Either (bookId, bookItemId) or endpointId is required.");
        }

        var (runtimeErrorResult, robotId) = await ResolveGuidanceRobotAsync(
            sessions, jobData, targetMapId, request.RobotId, cancellationToken);
        if (runtimeErrorResult is not null)
            return runtimeErrorResult;

        request = request with { Query = queryName, RobotId = robotId, EndpointId = targetEndpointId };
        var baseUrl = ResolveBackendBaseUrl(request.BackendBaseUrl, configuration);

        return await ExecuteWithGuidanceExceptionHandlingAsync(async () =>
        {
            var result = await service.StartAsync(request, baseUrl, cancellationToken);
            if (result.Workflow is null)
            {
                return WorkflowConfigurationProblem(
                    $"No active workflow with type '{BookGuidanceWorkflow.Code}' was found.");
            }

            if (!result.IsAccepted)
            {
                return UnprocessableEntity(new
                {
                    code = GuidanceErrorCodes.RobotRejected,
                    message = "Robot runtime did not accept the book guidance workflow.",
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

    /// <summary>Gửi câu trả lời hoặc sự kiện tương tác cho một lần chạy hướng dẫn.</summary>
    [HttpPost("events")]
    [AllowAnonymous]
    public Task<IActionResult> SubmitEvent(BookGuidanceEventRequest request, CancellationToken cancellationToken) =>
        HandleSubmitEventAsync(
            request.EventType,
            request.JobId,
            () => service.SubmitEventAsync(request, cancellationToken));

    /// <summary>Lấy trạng thái hiện tại của lần chạy hướng dẫn.</summary>
    [HttpGet("executions/{jobId}")]
    [AllowAnonymous]
    public Task<IActionResult> GetExecution(string jobId, CancellationToken cancellationToken) =>
        HandleGetExecutionAsync(() => service.GetExecutionAsync(jobId, cancellationToken));

    /// <summary>Đánh dấu Job hướng dẫn hoàn thành hoặc thất bại.</summary>
    [HttpPost("jobs/{jobId:guid}/complete")]
    [AllowAnonymous]
    public async Task<IActionResult> CompleteJob(Guid jobId, CompleteBookGuidanceRequest request, CancellationToken cancellationToken)
    {
        return await service.CompleteTaskAsync(jobId, request, cancellationToken)
            ? NoContent()
            : NotFound();
    }

    protected override string WorkflowConfigurationProblemTitle =>
        "Book guidance workflow is not configured correctly";

    protected override IActionResult? MapGuidanceException(Exception exception) => exception switch
    {
        BookGuidanceWorkflowConfigurationException configEx => WorkflowConfigurationProblem(configEx.Message),
        BookGuidanceRobotUnavailableException unavailableEx => RobotUnavailableProblem(unavailableEx.Message),
        BookGuidanceExecutionNotFoundException notFoundEx => NotFound(new { message = notFoundEx.Message }),
        _ => null
    };
}
