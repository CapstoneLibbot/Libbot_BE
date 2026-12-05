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
    public async Task<IReadOnlyList<BookIssue>> GetIssuesAsync(
        string? status,
        CancellationToken cancellationToken)
    {
        var query = db.BookIssues.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(item => item.Status == status.Trim());

        return await query
            .OrderByDescending(item => item.IssueDate)
            .ThenByDescending(item => item.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BookIssue>> GetReturnReceiptsAsync(CancellationToken cancellationToken) =>
        await db.BookIssues.AsNoTracking()
            .Where(item => item.IssueType == "RETURN")
            .OrderByDescending(item => item.IssueDate)
            .ThenByDescending(item => item.Id)
            .ToListAsync(cancellationToken);

    public Task<BookIssue?> GetIssueAsync(Guid id, CancellationToken cancellationToken) =>
        db.BookIssues.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);

    public Task<BookIssue?> GetIssueForUpdateAsync(Guid id, CancellationToken cancellationToken) =>
        db.BookIssues.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);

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
