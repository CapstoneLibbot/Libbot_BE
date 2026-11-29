using LiBot.Application.Models;
using LiBot.Domain.Enums;
using LiBot.Domain.Inventory;
using LiBot.Domain.Library;
using LiBot.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using LiBot.Api.Authentication;
using Microsoft.AspNetCore.Authorization;

namespace LiBot.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.LibraryManagement)]
[Route("api/book-loans")]
[Route("api/book-issues")]
public sealed class BookLendingController(LiBotDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<BookLoanResponse>>> GetLoans(
        [FromQuery] string? status,
        CancellationToken cancellationToken)
    {
        var query = db.BookIssues.AsNoTracking()
            .Where(item => item.IssueType == "BORROW" || item.IssueType == "BORROW_LOAN")
            .AsQueryable();
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(item => item.Status == status.Trim());

        var issues = await query.OrderByDescending(item => item.IssueDate).ThenByDescending(item => item.Id)
            .ToListAsync(cancellationToken);
        return Ok(await BuildLoanResponsesAsync(issues, cancellationToken));
    }

    [HttpGet("book-items")]
    public async Task<ActionResult<IReadOnlyList<BookItemLoanCandidateResponse>>> GetBookItems(
        [FromQuery] Guid? bookId,
        [FromQuery] Guid? shelfLevelId,
        [FromQuery] string? barcode,
        [FromQuery] bool availableOnly = true,
        CancellationToken cancellationToken = default)
    {
        var query = db.BookItems.AsNoTracking().AsQueryable();
        if (bookId is Guid requestedBookId)
            query = query.Where(item => item.BookId == requestedBookId);
        if (shelfLevelId is Guid requestedShelfLevelId)
            query = query.Where(item => item.CurrentShelfLevelId == requestedShelfLevelId);
        if (!string.IsNullOrWhiteSpace(barcode))
            query = query.Where(item => item.Barcode == barcode.Trim());
        if (availableOnly)
            query = query.Where(item => item.Status == BookItemStatus.Available);

        var items = await query.OrderBy(item => item.Barcode).ToListAsync(cancellationToken);
        return Ok(items.Select(ToCandidate).ToList());
    }

    [HttpGet("book-items/{bookItemId:guid}/loan")]
    public async Task<ActionResult<BookLoanResponse>> GetActiveLoanByBookItem(
        Guid bookItemId,
        CancellationToken cancellationToken)
    {
        var issueId = await (
            from detail in db.BookIssueDetails.AsNoTracking()
            join loan in db.BookIssues.AsNoTracking() on detail.IssueId equals loan.Id
            where detail.BookItemId == bookItemId
                && (loan.IssueType == "BORROW" || loan.IssueType == "BORROW_LOAN")
                && loan.Status != "Returned"
                && loan.Status != "Cancelled"
            orderby loan.IssueDate descending, loan.Id descending
            select loan.Id).FirstOrDefaultAsync(cancellationToken);

        if (issueId == Guid.Empty)
            return NotFound(new { message = "Book item hiện không thuộc phiếu mượn đang hoạt động." });

        var issue = await db.BookIssues.AsNoTracking()
            .FirstAsync(item => item.Id == issueId, cancellationToken);
        return Ok((await BuildLoanResponsesAsync([issue], cancellationToken)).Single());
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<BookLoanResponse>> GetLoan(Guid id, CancellationToken cancellationToken)
    {
        var issue = await db.BookIssues.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (issue is null) return NotFound(new { message = "Book loan was not found." });
        return Ok((await BuildLoanResponsesAsync([issue], cancellationToken)).Single());
    }

    [HttpPost]
    public async Task<ActionResult<BookLoanResponse>> Borrow(
        [FromBody] BorrowBooksRequest request,
        CancellationToken cancellationToken)
    {
        var ids = NormalizeIds(request.BookItemIds ?? []);
        if (ids.Count == 0) return BadRequest(new { message = "At least one book item is required." });

        var items = await db.BookItems.Where(item => ids.Contains(item.Id)).ToListAsync(cancellationToken);
        if (items.Count != ids.Count)
            return NotFound(new { message = "One or more book items were not found." });
        if (items.Any(item => item.Status != BookItemStatus.Available))
            return Conflict(new { message = "Only available book items can be borrowed." });

        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken);
        var issue = new BookIssue("BORROW", "Borrowed", items.Count,
            DateOnly.FromDateTime(DateTime.UtcNow), request.Note);
        db.BookIssues.Add(issue);
        foreach (var item in items)
        {
            item.Borrow();
            db.BookIssueDetails.Add(new BookIssueDetail(issue.Id, item.Id));
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return CreatedAtAction(nameof(GetLoan), new { id = issue.Id },
            (await BuildLoanResponsesAsync([issue], cancellationToken)).Single());
    }

    [HttpPost("{id:guid}/return")]
    public async Task<ActionResult<BookLoanResponse>> Return(
        Guid id,
        [FromBody] ReturnBooksRequest? request,
        CancellationToken cancellationToken)
    {
        var issue = await db.BookIssues.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (issue is null) return NotFound(new { message = "Book loan was not found." });
        if (issue.Status is "Returned" or "Cancelled")
            return Conflict(new { message = $"Book loan is already {issue.Status.ToLowerInvariant()}." });

        var details = await db.BookIssueDetails.Where(item => item.IssueId == id).ToListAsync(cancellationToken);
        var loanItemIds = details.Select(item => item.BookItemId).ToHashSet();
        var loanItems = await db.BookItems
            .Where(item => loanItemIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var selectedIds = request?.BookItemIds is { Count: > 0 }
            ? NormalizeIds(request.BookItemIds)
            : details.Select(item => item.BookItemId).ToHashSet();
        if (selectedIds.Count == 0) return BadRequest(new { message = "At least one book item is required." });
        if (selectedIds.Any(itemId => details.All(detail => detail.BookItemId != itemId)))
            return BadRequest(new { message = "One or more book items do not belong to this loan." });

        var items = selectedIds
            .Where(itemId => loanItems.ContainsKey(itemId))
            .Select(itemId => loanItems[itemId])
            .ToList();
        if (items.Count != selectedIds.Count)
            return NotFound(new { message = "Không tìm thấy một hoặc nhiều BookItem thuộc phiếu mượn." });
        if (items.Any(item => item.Status != BookItemStatus.Borrowed))
            return Conflict(new { message = "One or more selected book items are not currently borrowed." });

        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken);
        var receipt = new BookIssue("RETURN", "Completed", items.Count,
            DateOnly.FromDateTime(DateTime.UtcNow), request?.Note);
        db.BookIssues.Add(receipt);
        foreach (var item in items)
        {
            item.ReturnToExpectedShelf();
            db.BookIssueDetails.Add(new BookIssueDetail(receipt.Id, item.Id, request?.Note));
        }

        var allReturned = loanItems.Values.All(item => item.Status != BookItemStatus.Borrowed);
        issue.UpdateStatus(allReturned ? "Returned" : "PartiallyReturned");
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Ok((await BuildLoanResponsesAsync([issue], cancellationToken)).Single() with
        {
            ReturnReceiptId = receipt.Id
        });
    }

    [HttpPatch("{id:guid}/status")]
    public async Task<ActionResult<BookLoanResponse>> UpdateStatus(
        Guid id,
        [FromBody] UpdateBookLoanStatusRequest request,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeLoanStatus(request.Status);
        if (normalized is null)
            return BadRequest(new { message = "status must be Pending, Borrowed, PartiallyReturned, Returned, Overdue or Cancelled." });

        var issue = await db.BookIssues.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (issue is null) return NotFound(new { message = "Book loan was not found." });
        if (normalized is "Returned" or "Cancelled")
            return BadRequest(new { message = "Use the return or cancel workflow endpoint to change a loan to this status." });

        issue.UpdateStatus(normalized);
        await db.SaveChangesAsync(cancellationToken);
        return Ok((await BuildLoanResponsesAsync([issue], cancellationToken)).Single());
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<BookLoanResponse>> Cancel(
        Guid id, CancellationToken cancellationToken)
    {
        var issue = await db.BookIssues.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (issue is null) return NotFound(new { message = "Book loan was not found." });
        if (issue.Status is "Returned" or "Cancelled")
            return Conflict(new { message = $"Book loan is already {issue.Status.ToLowerInvariant()}." });

        var details = await db.BookIssueDetails.Where(item => item.IssueId == id).ToListAsync(cancellationToken);
        var itemIds = details.Select(item => item.BookItemId).ToHashSet();
        var items = await db.BookItems.Where(item => itemIds.Contains(item.Id)).ToListAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var item in items.Where(item => item.Status == BookItemStatus.Borrowed))
            item.ReturnToExpectedShelf();
        issue.UpdateStatus("Cancelled");
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Ok((await BuildLoanResponsesAsync([issue], cancellationToken)).Single());
    }

    [HttpGet("returns")]
    [HttpGet("/api/book-receipts")]
    public async Task<ActionResult<IReadOnlyList<BookReturnResponse>>> GetReturns(CancellationToken cancellationToken)
    {
        var receipts = await db.BookIssues.AsNoTracking()
            .Where(item => item.IssueType == "RETURN")
            .OrderByDescending(item => item.IssueDate).ThenByDescending(item => item.Id)
            .ToListAsync(cancellationToken);
        var receiptIds = receipts.Select(item => item.Id).ToArray();
        var details = await db.BookIssueDetails.AsNoTracking()
            .Where(item => receiptIds.Contains(item.IssueId)).ToListAsync(cancellationToken);
        return Ok(receipts.Select(receipt => new BookReturnResponse(
            receipt.Id, receipt.IssueType, receipt.Status, receipt.IssueDate, receipt.Total, receipt.Note,
            details.Where(item => item.IssueId == receipt.Id).Select(item => item.BookItemId).ToList())).ToList());
    }

    private async Task<IReadOnlyList<BookLoanResponse>> BuildLoanResponsesAsync(
        IReadOnlyList<BookIssue> issues,
        CancellationToken cancellationToken)
    {
        var issueIds = issues.Select(item => item.Id).ToArray();
        var details = await db.BookIssueDetails.AsNoTracking()
            .Where(item => issueIds.Contains(item.IssueId)).ToListAsync(cancellationToken);
        var itemIds = details.Select(item => item.BookItemId).ToArray();
        var items = await db.BookItems.AsNoTracking()
            .Where(item => itemIds.Contains(item.Id)).ToDictionaryAsync(item => item.Id, cancellationToken);
        return issues.Select(issue => new BookLoanResponse(
            issue.Id,
            issue.IssueType,
            issue.Status,
            issue.IssueDate,
            issue.Total,
            issue.Note,
            details.Where(detail => detail.IssueId == issue.Id)
                .Where(detail => items.ContainsKey(detail.BookItemId))
                .Select(detail =>
                {
                    var item = items[detail.BookItemId];
                    return new BookLoanItemResponse(item.Id, item.BookId, item.Barcode, item.Status.ToString(),
                        item.ExpectedShelfLevelId, item.CurrentShelfLevelId);
                }).ToList())).ToList();
    }

    private static HashSet<Guid> NormalizeIds(IEnumerable<Guid> ids) =>
        ids.Where(id => id != Guid.Empty).ToHashSet();

    private static BookItemLoanCandidateResponse ToCandidate(BookItem item) =>
        new(item.Id, item.BookId, item.Barcode, item.Status.ToString(),
            item.ExpectedShelfLevelId, item.CurrentShelfLevelId);

    private static string? NormalizeLoanStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return null;
        var value = status.Trim();
        return new[] { "Pending", "Borrowed", "PartiallyReturned", "Returned", "Overdue", "Cancelled" }
            .FirstOrDefault(item => string.Equals(item, value, StringComparison.OrdinalIgnoreCase));
    }
}
