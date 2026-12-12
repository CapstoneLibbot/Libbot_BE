using LiBot.Application.BookLending.Models;
using LiBot.Application.BookLending.Ports;
using LiBot.Domain.Enums;
using LiBot.Domain.Inventory;
using LiBot.Domain.Library;

namespace LiBot.Application.BookLending.UseCases;

/// <summary>Coordinates book-lending rules without depending on HTTP or EF Core.</summary>
public sealed class BookLendingService(
    IBookLendingRepository repository,
    TimeProvider timeProvider) : IBookLendingService
{
    private static readonly string[] LoanStatuses =
        ["Pending", "Borrowed", "PartiallyReturned", "Returned", "Overdue", "Cancelled"];

    public async Task<BookLoanListResponse> GetLoansAsync(
        string? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var normalizedStatus = string.IsNullOrWhiteSpace(status) ? null : status.Trim();
        var (issues, totalCount) = await repository.GetLoansAsync(
            normalizedStatus, page, pageSize, cancellationToken);
        var items = await BuildLoanResponsesAsync(issues, cancellationToken);
        return new BookLoanListResponse(items, page, pageSize, totalCount,
            (int)Math.Ceiling(totalCount / (double)pageSize));
    }

    public async Task<BookLendingResult<BookLoanResponse>> GetLoanAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var issue = await repository.GetLoanAsync(id, cancellationToken);
        if (issue is null)
            return BookLendingResult<BookLoanResponse>.NotFound("Book loan was not found.");

        var response = await BuildLoanResponsesAsync([issue], cancellationToken);
        return BookLendingResult<BookLoanResponse>.Success(response.Single());
    }

    public async Task<BookLendingResult<BookLoanResponse>> BorrowAsync(
        BorrowBooksRequest request,
        CancellationToken cancellationToken)
    {
        var operation = await repository.ExecuteInTransactionAsync(async token =>
        {
            var ids = NormalizeIds(request.BookItemIds);
            if (ids.Count == 0)
                return BookLendingResult<BookIssue>.Invalid("At least one book item is required.");

            var items = await repository.GetBookItemsForUpdateAsync(ids, token);
            if (items.Count != ids.Count)
                return BookLendingResult<BookIssue>.NotFound("One or more book items were not found.");
            if (items.Any(item => item.Status != BookItemStatus.Available))
                return BookLendingResult<BookIssue>.Conflict("Only available book items can be borrowed.");

            var issue = new BookIssue(
                "BORROW",
                "Borrowed",
                items.Count,
                CurrentUtcDate(),
                request.Note);
            repository.AddIssue(issue);
            var issueDetails = new List<BookIssueDetail>(items.Count);
            foreach (var item in items)
            {
                item.Borrow();
                issueDetails.Add(new BookIssueDetail(issue.Id, item.Id));
            }

            repository.AddDetails(issueDetails);
            await repository.SaveChangesAsync(token);
            return BookLendingResult<BookIssue>.Success(issue);
        }, cancellationToken);

        if (!operation.Succeeded)
            return PropagateFailure<BookIssue, BookLoanResponse>(operation);

        var response = await BuildLoanResponsesAsync([operation.Value!], cancellationToken);
        return BookLendingResult<BookLoanResponse>.Success(response.Single());
    }

    public async Task<BookLendingResult<BookLoanResponse>> ReturnAsync(
        Guid id,
        ReturnBooksRequest? request,
        CancellationToken cancellationToken)
    {
        var operation = await repository.ExecuteInTransactionAsync(async token =>
        {
            var issue = await repository.GetLoanForUpdateAsync(id, token);
            if (issue is null)
                return BookLendingResult<(BookIssue Issue, Guid ReceiptId)>.NotFound(
                    "Book loan was not found.");
            if (issue.Status is "Returned" or "Cancelled")
                return BookLendingResult<(BookIssue Issue, Guid ReceiptId)>.Conflict(
                    $"Book loan is already {issue.Status.ToLowerInvariant()}.");

            var details = await repository.GetDetailsAsync(id, token);
            var selectedIds = request?.BookItemIds is { Count: > 0 }
                ? NormalizeIds(request.BookItemIds)
                : details.Select(item => item.BookItemId).ToHashSet();
            if (selectedIds.Count == 0)
                return BookLendingResult<(BookIssue Issue, Guid ReceiptId)>.Invalid(
                    "At least one book item is required.");
            if (selectedIds.Any(itemId => details.All(detail => detail.BookItemId != itemId)))
                return BookLendingResult<(BookIssue Issue, Guid ReceiptId)>.Invalid(
                    "One or more book items do not belong to this loan.");

            var items = await repository.GetBookItemsForUpdateAsync(selectedIds, token);
            if (items.Any(item => item.Status != BookItemStatus.Borrowed))
                return BookLendingResult<(BookIssue Issue, Guid ReceiptId)>.Conflict(
                    "One or more selected book items are not currently borrowed.");

            // Read the pre-return persisted state for items not selected in this partial return.
            var allLoanItemIds = details.Select(detail => detail.BookItemId).Distinct().ToArray();
            var persistedItems = await repository.GetBookItemsAsync(allLoanItemIds, token);
            var persistedItemsById = persistedItems.ToDictionary(item => item.Id);
            var allReturned = details.All(detail =>
                selectedIds.Contains(detail.BookItemId) ||
                (persistedItemsById.TryGetValue(detail.BookItemId, out var item) &&
                 item.Status != BookItemStatus.Borrowed));

            var receipt = new BookIssue(
                "RETURN",
                "Completed",
                items.Count,
                CurrentUtcDate(),
                request?.Note,
                id);
            repository.AddIssue(receipt);
            var receiptDetails = new List<BookIssueDetail>(items.Count);
            foreach (var item in items)
            {
                item.ReturnToExpectedShelf();
                receiptDetails.Add(new BookIssueDetail(receipt.Id, item.Id, request?.Note));
            }

            repository.AddDetails(receiptDetails);
            issue.UpdateStatus(allReturned ? "Returned" : "PartiallyReturned");
            await repository.SaveChangesAsync(token);
            return BookLendingResult<(BookIssue Issue, Guid ReceiptId)>.Success((issue, receipt.Id));
        }, cancellationToken);

        if (!operation.Succeeded)
            return PropagateFailure<(BookIssue Issue, Guid ReceiptId), BookLoanResponse>(operation);

        var (returnedIssue, receiptId) = operation.Value;
        var response = (await BuildLoanResponsesAsync([returnedIssue], cancellationToken)).Single() with
        {
            ReturnReceiptId = receiptId
        };
        return BookLendingResult<BookLoanResponse>.Success(response);
    }

    public async Task<BookLendingResult<BookLoanResponse>> UpdateStatusAsync(
        Guid id,
        UpdateBookLoanStatusRequest request,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeLoanStatus(request.Status);
        if (normalized is null)
            return BookLendingResult<BookLoanResponse>.Invalid(
                "status must be Pending, Borrowed, PartiallyReturned, Returned, Overdue or Cancelled.");

        var issue = await repository.GetLoanForUpdateAsync(id, cancellationToken);
        if (issue is null)
            return BookLendingResult<BookLoanResponse>.NotFound("Book loan was not found.");
        if (normalized != "Overdue")
            return BookLendingResult<BookLoanResponse>.Invalid(
                "Only the Overdue status can be set directly. Use the return or cancel workflow to change other statuses.");
        if (issue.Status is not ("Borrowed" or "PartiallyReturned" or "Overdue"))
            return BookLendingResult<BookLoanResponse>.Conflict(
                "Only an active borrowed loan can be marked overdue.");

        issue.UpdateStatus(normalized);
        await repository.SaveChangesAsync(cancellationToken);
        var response = await BuildLoanResponsesAsync([issue], cancellationToken);
        return BookLendingResult<BookLoanResponse>.Success(response.Single());
    }

    public async Task<BookLendingResult<BookLoanResponse>> UpdateNoteAsync(
        Guid id,
        UpdateBookLoanNoteRequest request,
        CancellationToken cancellationToken)
    {
        var issue = await repository.GetLoanForUpdateAsync(id, cancellationToken);
        if (issue is null)
            return BookLendingResult<BookLoanResponse>.NotFound("Book loan was not found.");

        issue.UpdateNote(request.Note);
        await repository.SaveChangesAsync(cancellationToken);
        var response = await BuildLoanResponsesAsync([issue], cancellationToken);
        return BookLendingResult<BookLoanResponse>.Success(response.Single());
    }

    public async Task<BookLendingResult<BookLoanResponse>> CancelAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var operation = await repository.ExecuteInTransactionAsync(async token =>
        {
            var issue = await repository.GetLoanForUpdateAsync(id, token);
            if (issue is null)
                return BookLendingResult<BookIssue>.NotFound("Book loan was not found.");
            if (issue.Status is "Returned" or "Cancelled")
                return BookLendingResult<BookIssue>.Conflict(
                    $"Book loan is already {issue.Status.ToLowerInvariant()}.");

            var details = await repository.GetDetailsAsync(id, token);
            var itemIds = details.Select(detail => detail.BookItemId).ToHashSet();
            var items = await repository.GetBookItemsForUpdateAsync(itemIds, token);
            foreach (var item in items.Where(item => item.Status == BookItemStatus.Borrowed))
                item.ReturnToExpectedShelf();
            issue.UpdateStatus("Cancelled");
            await repository.SaveChangesAsync(token);
            return BookLendingResult<BookIssue>.Success(issue);
        }, cancellationToken);

        if (!operation.Succeeded)
            return PropagateFailure<BookIssue, BookLoanResponse>(operation);

        var response = await BuildLoanResponsesAsync([operation.Value!], cancellationToken);
        return BookLendingResult<BookLoanResponse>.Success(response.Single());
    }

    public async Task<BookReturnListResponse> GetReturnsAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var (receipts, totalCount) = await repository.GetReturnReceiptsAsync(
            page, pageSize, cancellationToken);
        var receiptIds = receipts.Select(item => item.Id).ToArray();
        var details = await repository.GetDetailsAsync(receiptIds, cancellationToken);
        var items = receipts.Select(receipt => new BookReturnResponse(
            receipt.Id,
            receipt.RelatedIssueId,
            receipt.IssueType,
            receipt.Status,
            receipt.IssueDate,
            receipt.Total,
            receipt.Note,
            details.Where(item => item.IssueId == receipt.Id)
                .Select(item => item.BookItemId)
                .ToList(),
            details.Where(item => item.IssueId == receipt.Id)
                .Select(item => new BookReturnItemResponse(item.BookItemId, item.Note))
                .ToList())).ToList();
        return new BookReturnListResponse(items, page, pageSize, totalCount,
            (int)Math.Ceiling(totalCount / (double)pageSize));
    }

    public async Task<BookLendingResult<BookReturnResponse>> UpdateReturnAsync(
        Guid id,
        UpdateBookReturnRequest request,
        CancellationToken cancellationToken)
    {
        var receipt = await repository.GetReturnReceiptForUpdateAsync(id, cancellationToken);
        if (receipt is null)
            return BookLendingResult<BookReturnResponse>.NotFound("Book return receipt was not found.");

        receipt.UpdateNote(request.Note);
        await repository.SaveChangesAsync(cancellationToken);
        return BookLendingResult<BookReturnResponse>.Success(
            await BuildReturnResponseAsync(receipt, cancellationToken));
    }

    public async Task<BookLendingResult<object>> DeleteReturnAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var operation = await repository.ExecuteInTransactionAsync(async token =>
        {
            var receipt = await repository.GetReturnReceiptForUpdateAsync(id, token);
            if (receipt is null)
                return BookLendingResult<object>.NotFound("Book return receipt was not found.");
            if (receipt.RelatedIssueId is not Guid loanId || loanId == Guid.Empty)
                return BookLendingResult<object>.Conflict(
                    "This return receipt is not linked to its original book loan and cannot be deleted safely.");

            var loan = await repository.GetLoanForUpdateAsync(loanId, token);
            if (loan is null)
                return BookLendingResult<object>.Conflict(
                    "The original book loan for this return receipt was not found.");

            var receiptDetails = await repository.GetDetailsForUpdateAsync(id, token);
            var itemIds = receiptDetails.Select(item => item.BookItemId).Distinct().ToArray();
            var loanDetails = await repository.GetDetailsAsync(loanId, token);
            var loanItemIds = loanDetails.Select(item => item.BookItemId).ToHashSet();
            if (itemIds.Any(itemId => !loanItemIds.Contains(itemId)))
                return BookLendingResult<object>.Conflict(
                    "The return receipt contains a book that does not belong to its linked loan.");

            var items = await repository.GetBookItemsForUpdateAsync(itemIds, token);
            if (items.Count != itemIds.Length)
                return BookLendingResult<object>.Conflict(
                    "One or more books in this return receipt no longer exist.");
            if (items.Any(item => item.Status != BookItemStatus.Available))
                return BookLendingResult<object>.Conflict(
                    "The return receipt cannot be deleted because one or more books have already been used in another transaction.");

            var otherReceipts = await repository.GetReturnReceiptsForLoanAsync(loanId, token);
            var otherReceiptIds = otherReceipts
                .Where(item => item.Id != id)
                .Select(item => item.Id)
                .ToArray();
            var otherDetails = await repository.GetDetailsAsync(otherReceiptIds, token);
            var returnedItemIds = otherDetails
                .Select(item => item.BookItemId)
                .Where(loanItemIds.Contains)
                .ToHashSet();

            foreach (var item in items)
                item.Borrow();

            var nextStatus = returnedItemIds.Count == 0
                ? "Borrowed"
                : returnedItemIds.IsSupersetOf(loanItemIds) ? "Returned" : "PartiallyReturned";
            loan.UpdateStatus(nextStatus);
            repository.RemoveDetails(receiptDetails);
            repository.RemoveIssue(receipt);
            await repository.SaveChangesAsync(token);
            return BookLendingResult<object>.Success(new { id });
        }, cancellationToken);

        return operation;
    }

    private async Task<IReadOnlyList<BookLoanResponse>> BuildLoanResponsesAsync(
        IReadOnlyList<BookIssue> issues,
        CancellationToken cancellationToken)
    {
        var issueIds = issues.Select(item => item.Id).ToArray();
        var details = await repository.GetDetailsAsync(issueIds, cancellationToken);
        var itemIds = details.Select(item => item.BookItemId).Distinct().ToArray();
        var items = await repository.GetBookItemsAsync(itemIds, cancellationToken);
        var itemsById = items.ToDictionary(item => item.Id);

        return issues.Select(issue => new BookLoanResponse(
            issue.Id,
            issue.IssueType,
            issue.Status,
            issue.IssueDate,
            issue.Total,
            issue.Note,
            details.Where(detail => detail.IssueId == issue.Id)
                .Where(detail => itemsById.ContainsKey(detail.BookItemId))
                .Select(detail =>
                {
                    var item = itemsById[detail.BookItemId];
                    return new BookLoanItemResponse(
                        item.Id,
                        item.BookId,
                        item.Barcode,
                        item.Status.ToString(),
                        item.ExpectedShelfLevelId,
                        item.CurrentShelfLevelId,
                        detail.Note);
                }).ToList())).ToList();
    }

    private async Task<BookReturnResponse> BuildReturnResponseAsync(
        BookIssue receipt,
        CancellationToken cancellationToken)
    {
        var details = await repository.GetDetailsAsync(receipt.Id, cancellationToken);
        return new BookReturnResponse(
            receipt.Id,
            receipt.RelatedIssueId,
            receipt.IssueType,
            receipt.Status,
            receipt.IssueDate,
            receipt.Total,
            receipt.Note,
            details.Select(item => item.BookItemId).ToList(),
            details.Select(item => new BookReturnItemResponse(item.BookItemId, item.Note)).ToList());
    }

    private DateOnly CurrentUtcDate() => DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);

    private static BookLendingResult<TTarget> PropagateFailure<TSource, TTarget>(
        BookLendingResult<TSource> result) =>
        new(result.Failure, Message: result.Message);

    private static HashSet<Guid> NormalizeIds(IEnumerable<Guid>? ids) =>
        (ids ?? Array.Empty<Guid>()).Where(id => id != Guid.Empty).ToHashSet();

    private static string? NormalizeLoanStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return null;
        var value = status.Trim();
        return LoanStatuses.FirstOrDefault(item =>
            string.Equals(item, value, StringComparison.OrdinalIgnoreCase));
    }
}
