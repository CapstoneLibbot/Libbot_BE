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

    public async Task<IReadOnlyList<BookLoanResponse>> GetLoansAsync(
        string? status,
        CancellationToken cancellationToken)
    {
        var normalizedStatus = string.IsNullOrWhiteSpace(status) ? null : status.Trim();
        var issues = await repository.GetIssuesAsync(normalizedStatus, cancellationToken);
        return await BuildLoanResponsesAsync(issues, cancellationToken);
    }

    public async Task<BookLendingResult<BookLoanResponse>> GetLoanAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var issue = await repository.GetIssueAsync(id, cancellationToken);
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
            var issue = await repository.GetIssueForUpdateAsync(id, token);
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
                request?.Note);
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

        var issue = await repository.GetIssueForUpdateAsync(id, cancellationToken);
        if (issue is null)
            return BookLendingResult<BookLoanResponse>.NotFound("Book loan was not found.");
        if (normalized is "Returned" or "Cancelled")
            return BookLendingResult<BookLoanResponse>.Invalid(
                "Use the return or cancel workflow endpoint to change a loan to this status.");

        issue.UpdateStatus(normalized);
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
            var issue = await repository.GetIssueForUpdateAsync(id, token);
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

    public async Task<IReadOnlyList<BookReturnResponse>> GetReturnsAsync(
        CancellationToken cancellationToken)
    {
        var receipts = await repository.GetReturnReceiptsAsync(cancellationToken);
        var receiptIds = receipts.Select(item => item.Id).ToArray();
        var details = await repository.GetDetailsAsync(receiptIds, cancellationToken);
        return receipts.Select(receipt => new BookReturnResponse(
            receipt.Id,
            receipt.IssueType,
            receipt.Status,
            receipt.IssueDate,
            receipt.Total,
            receipt.Note,
            details.Where(item => item.IssueId == receipt.Id)
                .Select(item => item.BookItemId)
                .ToList())).ToList();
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
                        item.CurrentShelfLevelId);
                }).ToList())).ToList();
    }

    private DateOnly CurrentUtcDate() => DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);

    private static BookLendingResult<TTarget> PropagateFailure<TSource, TTarget>(
        BookLendingResult<TSource> result) =>
        new(result.Failure, Message: result.Message);

    private static HashSet<Guid> NormalizeIds(IEnumerable<Guid> ids) =>
        ids.Where(id => id != Guid.Empty).ToHashSet();

    private static string? NormalizeLoanStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return null;
        var value = status.Trim();
        return LoanStatuses.FirstOrDefault(item =>
            string.Equals(item, value, StringComparison.OrdinalIgnoreCase));
    }
}
