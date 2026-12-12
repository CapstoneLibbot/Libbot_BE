using System.Data;
using LiBot.Application.BookLending.Ports;
using LiBot.Application.Interfaces;
using LiBot.Domain.Inventory;
using LiBot.Domain.Library;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

/// <summary>EF Core adapter for book-lending persistence operations.</summary>
public sealed class BookLendingRepository(LiBotDbContext db) : IBookLendingRepository
{
    public async Task<(IReadOnlyList<BookIssue> Items, int TotalCount)> GetLoansAsync(
        string? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = db.BookIssues.AsNoTracking().Where(item => item.IssueType == "BORROW");
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(item => item.Status.ToLower() == status.Trim().ToLower());

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(item => item.IssueDate)
            .ThenByDescending(item => item.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return (items, totalCount);
    }

    public async Task<(IReadOnlyList<BookIssue> Items, int TotalCount)> GetReturnReceiptsAsync(
        int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = db.BookIssues.AsNoTracking().Where(item => item.IssueType == "RETURN");
        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(item => item.IssueDate)
            .ThenByDescending(item => item.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return (items, totalCount);
    }

    public Task<BookIssue?> GetLoanAsync(Guid id, CancellationToken cancellationToken) =>
        db.BookIssues.AsNoTracking().FirstOrDefaultAsync(
            item => item.Id == id && item.IssueType == "BORROW", cancellationToken);

    public Task<BookIssue?> GetLoanForUpdateAsync(Guid id, CancellationToken cancellationToken) =>
        db.BookIssues.FirstOrDefaultAsync(
            item => item.Id == id && item.IssueType == "BORROW", cancellationToken);

    public Task<BookIssue?> GetReturnReceiptForUpdateAsync(Guid id, CancellationToken cancellationToken) =>
        db.BookIssues.FirstOrDefaultAsync(
            item => item.Id == id && item.IssueType == "RETURN", cancellationToken);

    public async Task<IReadOnlyList<BookIssue>> GetReturnReceiptsForLoanAsync(
        Guid loanId, CancellationToken cancellationToken) =>
        await db.BookIssues.AsNoTracking()
            .Where(item => item.IssueType == "RETURN" && item.RelatedIssueId == loanId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<BookIssueDetail>> GetDetailsAsync(
        Guid issueId,
        CancellationToken cancellationToken) =>
        await db.BookIssueDetails.AsNoTracking()
            .Where(item => item.IssueId == issueId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<BookIssueDetail>> GetDetailsAsync(
        IReadOnlyCollection<Guid> issueIds,
        CancellationToken cancellationToken)
    {
        if (issueIds.Count == 0) return [];

        return await db.BookIssueDetails.AsNoTracking()
            .Where(item => issueIds.Contains(item.IssueId))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BookIssueDetail>> GetDetailsForUpdateAsync(
        Guid issueId, CancellationToken cancellationToken) =>
        await db.BookIssueDetails
            .Where(item => item.IssueId == issueId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<BookItem>> GetBookItemsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return [];

        return await db.BookItems.AsNoTracking()
            .Where(item => ids.Contains(item.Id))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BookItem>> GetBookItemsForUpdateAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return [];

        return await db.BookItems
            .Where(item => ids.Contains(item.Id))
            .ToListAsync(cancellationToken);
    }

    public void AddIssue(BookIssue issue) => db.BookIssues.Add(issue);

    public void AddDetails(IEnumerable<BookIssueDetail> details) => db.BookIssueDetails.AddRange(details);

    public void RemoveIssue(BookIssue issue) => db.BookIssues.Remove(issue);

    public void RemoveDetails(IEnumerable<BookIssueDetail> details) => db.BookIssueDetails.RemoveRange(details);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    public async Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);
        var result = await operation(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
