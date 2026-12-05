using LiBot.Application.BookLending.Models;
using LiBot.Application.BookLending.Ports;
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
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<BookLoanResponse>>> GetLoans(
        [FromQuery] string? status,
        CancellationToken cancellationToken) =>
        Ok(await bookLending.GetLoansAsync(status, cancellationToken));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<BookLoanResponse>> GetLoan(Guid id, CancellationToken cancellationToken) =>
        ToActionResult(await bookLending.GetLoanAsync(id, cancellationToken));

    [HttpPost]
    public async Task<ActionResult<BookLoanResponse>> Borrow(
        [FromBody] BorrowBooksRequest request,
        CancellationToken cancellationToken)
    {
        var result = await bookLending.BorrowAsync(request, cancellationToken);
        if (!result.Succeeded)
            return ToActionResult(result);

        var loan = result.Value!;
        return CreatedAtAction(nameof(GetLoan), new { id = loan.Id }, loan);
    }

    [HttpPost("{id:guid}/return")]
    public async Task<ActionResult<BookLoanResponse>> Return(
        Guid id,
        [FromBody] ReturnBooksRequest? request,
        CancellationToken cancellationToken) =>
        ToActionResult(await bookLending.ReturnAsync(id, request, cancellationToken));

    [HttpPatch("{id:guid}/status")]
    public async Task<ActionResult<BookLoanResponse>> UpdateStatus(
        Guid id,
        [FromBody] UpdateBookLoanStatusRequest request,
        CancellationToken cancellationToken) =>
        ToActionResult(await bookLending.UpdateStatusAsync(id, request, cancellationToken));

    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<BookLoanResponse>> Cancel(
        Guid id,
        CancellationToken cancellationToken) =>
        ToActionResult(await bookLending.CancelAsync(id, cancellationToken));

    [HttpGet("returns")]
    public async Task<ActionResult<IReadOnlyList<BookReturnResponse>>> GetReturns(
        CancellationToken cancellationToken) =>
        Ok(await bookLending.GetReturnsAsync(cancellationToken));

    private static ActionResult<T> ToActionResult<T>(BookLendingResult<T> result) => result.Failure switch
    {
        BookLendingFailure.None => new OkObjectResult(result.Value),
        BookLendingFailure.InvalidRequest => new BadRequestObjectResult(new { message = result.Message }),
        BookLendingFailure.NotFound => new NotFoundObjectResult(new { message = result.Message }),
        BookLendingFailure.Conflict => new ConflictObjectResult(new { message = result.Message }),
        _ => new ObjectResult(new { message = "An unexpected application result was returned." })
        {
            StatusCode = StatusCodes.Status500InternalServerError
        }
    };
}
