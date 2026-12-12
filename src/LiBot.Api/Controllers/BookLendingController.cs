using LiBot.Application.BookLending.Models;
using LiBot.Application.BookLending.Ports;
using LiBot.Application.Models;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Controllers;

/// <summary>HTTP adapter for book loan and return workflows.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.LibraryManagement)]
[Route("api/book-loans")]
public sealed class BookLendingController(IBookLendingService bookLending) : ControllerBase
{
    private static readonly string[] LoanStatuses =
        ["Pending", "Borrowed", "PartiallyReturned", "Returned", "Overdue", "Cancelled"];

    [HttpGet]
    public async Task<ActionResult<BaseResponse<BookLoanListResponse>>> GetLoans(
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue
            ? BadRequest(Error("page phải lớn hơn hoặc bằng 1 và pageSize phải từ 1 đến 100."))
            : !string.IsNullOrWhiteSpace(status) && !LoanStatuses.Contains(status.Trim(), StringComparer.OrdinalIgnoreCase)
                ? BadRequest(Error("status phải là Pending, Borrowed, PartiallyReturned, Returned, Overdue hoặc Cancelled."))
            : Ok(new BaseResponse<BookLoanListResponse>(
                await bookLending.GetLoansAsync(status, page, pageSize, cancellationToken)));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<BaseResponse<BookLoanResponse>>> GetLoan(Guid id, CancellationToken cancellationToken) =>
        ToActionResult(await bookLending.GetLoanAsync(id, cancellationToken));

    [HttpPost]
    public async Task<ActionResult<BaseResponse<BookLoanResponse>>> Borrow(
        [FromBody] BorrowBooksRequest request,
        CancellationToken cancellationToken)
    {
        var result = await bookLending.BorrowAsync(request, cancellationToken);
        if (!result.Succeeded)
            return ToActionResult(result);

        var loan = result.Value!;
        return CreatedAtAction(nameof(GetLoan), new { id = loan.Id }, new BaseResponse<BookLoanResponse>(loan));
    }

    [HttpPost("{id:guid}/return")]
    public async Task<ActionResult<BaseResponse<BookLoanResponse>>> Return(
        Guid id,
        [FromBody] ReturnBooksRequest? request,
        CancellationToken cancellationToken) =>
        ToActionResult(await bookLending.ReturnAsync(id, request, cancellationToken));

    [HttpPatch("{id:guid}/status")]
    public async Task<ActionResult<BaseResponse<BookLoanResponse>>> UpdateStatus(
        Guid id,
        [FromBody] UpdateBookLoanStatusRequest request,
        CancellationToken cancellationToken) =>
        ToActionResult(await bookLending.UpdateStatusAsync(id, request, cancellationToken));

    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<BaseResponse<BookLoanResponse>>> Cancel(
        Guid id,
        CancellationToken cancellationToken) =>
        ToActionResult(await bookLending.CancelAsync(id, cancellationToken));

    [HttpPatch("{id:guid}/note")]
    public async Task<ActionResult<BaseResponse<BookLoanResponse>>> UpdateNote(
        Guid id,
        [FromBody] UpdateBookLoanNoteRequest request,
        CancellationToken cancellationToken) =>
        ToActionResult(await bookLending.UpdateNoteAsync(id, request, cancellationToken));

    [HttpGet("returns")]
    public async Task<ActionResult<BaseResponse<BookReturnListResponse>>> GetReturns(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue)
            return BadRequest(Error("page phải lớn hơn hoặc bằng 1 và pageSize phải từ 1 đến 100."));
        return Ok(new BaseResponse<BookReturnListResponse>(
            await bookLending.GetReturnsAsync(page, pageSize, cancellationToken)));
    }

    [HttpPatch("returns/{id:guid}")]
    public async Task<ActionResult<BaseResponse<BookReturnResponse>>> UpdateReturn(
        Guid id,
        [FromBody] UpdateBookReturnRequest request,
        CancellationToken cancellationToken) =>
        ToActionResult(await bookLending.UpdateReturnAsync(id, request, cancellationToken));

    [HttpDelete("returns/{id:guid}")]
    public async Task<ActionResult<BaseResponse<object>>> DeleteReturn(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await bookLending.DeleteReturnAsync(id, cancellationToken);
        if (result.Failure != BookLendingFailure.None)
            return ToActionResult(result);
        return Ok(BaseResponse<object>.SuccessMessage("Đã xóa biên nhận trả sách và hoàn tác trạng thái sách."));
    }

    private static ActionResult<BaseResponse<T>> ToActionResult<T>(BookLendingResult<T> result) => result.Failure switch
    {
        BookLendingFailure.None => new OkObjectResult(new BaseResponse<T>(result.Value)),
        BookLendingFailure.InvalidRequest => new BadRequestObjectResult(BaseResponse<T>.Failure(result.Message!)),
        BookLendingFailure.NotFound => new NotFoundObjectResult(BaseResponse<T>.Failure(result.Message!)),
        BookLendingFailure.Conflict => new ConflictObjectResult(BaseResponse<T>.Failure(result.Message!)),
        _ => new ObjectResult(BaseResponse<T>.Failure("Đã xảy ra lỗi không xác định khi xử lý phiếu mượn."))
        {
            StatusCode = StatusCodes.Status500InternalServerError
        }
    };

    private static BaseResponse<object> Error(string message) => BaseResponse<object>.Failure(message);
}
