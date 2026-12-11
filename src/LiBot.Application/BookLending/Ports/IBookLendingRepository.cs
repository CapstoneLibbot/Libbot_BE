using LiBot.Domain.Inventory;
using LiBot.Domain.Library;

namespace LiBot.Application.BookLending.Ports;

/// <summary>Persistence boundary for the book lending use cases.</summary>
public interface IBookLendingRepository
{
    Task<(IReadOnlyList<BookIssue> Items, int TotalCount)> GetLoansAsync(
        string? status, int page, int pageSize, CancellationToken cancellationToken);
    Task<(IReadOnlyList<BookIssue> Items, int TotalCount)> GetReturnReceiptsAsync(
        int page, int pageSize, CancellationToken cancellationToken);
    Task<BookIssue?> GetLoanAsync(Guid id, CancellationToken cancellationToken);
    Task<BookIssue?> GetLoanForUpdateAsync(Guid id, CancellationToken cancellationToken);
    Task<BookIssue?> GetReturnReceiptForUpdateAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<BookIssue>> GetReturnReceiptsForLoanAsync(Guid loanId, CancellationToken cancellationToken);
    Task<IReadOnlyList<BookIssueDetail>> GetDetailsAsync(Guid issueId, CancellationToken cancellationToken);
    Task<IReadOnlyList<BookIssueDetail>> GetDetailsAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<BookIssueDetail>> GetDetailsForUpdateAsync(Guid issueId, CancellationToken cancellationToken);
    Task<IReadOnlyList<BookItem>> GetBookItemsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<BookItem>> GetBookItemsForUpdateAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken);
    void AddIssue(BookIssue issue);
    void AddDetails(IEnumerable<BookIssueDetail> details);
    void RemoveIssue(BookIssue issue);
    void RemoveDetails(IEnumerable<BookIssueDetail> details);
    Task SaveChangesAsync(CancellationToken cancellationToken);
    Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken);
}
