using LiBot.Application.BookLending.Models;
using LiBot.Application.BookLending.UseCases;
using LiBot.Domain.Enums;
using LiBot.Domain.Inventory;
using LiBot.Domain.Library;
using LiBot.Infrastructure.Persistence;
using LiBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class BookLendingTests
{
    [Fact]
    public async Task LoanQueriesExcludeReturnReceiptsAndArePaginated()
    {
        await using var db = CreateDbContext();
        db.BookIssues.AddRange(
            new BookIssue("BORROW", "Borrowed", 1),
            new BookIssue("RETURN", "Completed", 1),
            new BookIssue("BORROW", "Overdue", 1));
        await db.SaveChangesAsync();

        var repository = new BookLendingRepository(db);
        var (loans, totalLoans) = await repository.GetLoansAsync(null, 1, 1, default);
        var (returns, totalReturns) = await repository.GetReturnReceiptsAsync(1, 10, default);

        Assert.Equal(2, totalLoans);
        Assert.Single(loans);
        Assert.Equal("BORROW", loans[0].IssueType);
        Assert.Equal(1, totalReturns);
        Assert.Equal("RETURN", Assert.Single(returns).IssueType);
    }

    [Fact]
    public async Task UpdateNoteChangesLoanNoteAndStatusCannotReopenCancelledLoan()
    {
        await using var db = CreateDbContext();
        var loan = new BookIssue("BORROW", "Cancelled", 1, note: "old note");
        db.BookIssues.Add(loan);
        await db.SaveChangesAsync();

        var service = new BookLendingService(new BookLendingRepository(db), TimeProvider.System);
        var updated = await service.UpdateNoteAsync(
            loan.Id, new UpdateBookLoanNoteRequest(" revised note "), default);
        var statusChange = await service.UpdateStatusAsync(
            loan.Id, new UpdateBookLoanStatusRequest("Overdue"), default);

        Assert.True(updated.Succeeded);
        Assert.Equal("revised note", updated.Value!.Note);
        Assert.Equal("Cancelled", (await db.BookIssues.SingleAsync()).Status);
        Assert.Equal(LiBot.Application.BookLending.Models.BookLendingFailure.Conflict, statusChange.Failure);
    }

    [Fact]
    public async Task UpdateReturnChangesReceiptNote()
    {
        await using var db = CreateDbContext();
        var loan = new BookIssue("BORROW", "PartiallyReturned", 1);
        var receipt = new BookIssue("RETURN", "Completed", 1, relatedIssueId: loan.Id);
        db.BookIssues.AddRange(loan, receipt);
        db.BookIssueDetails.Add(new BookIssueDetail(receipt.Id, Guid.NewGuid(), "old note"));
        await db.SaveChangesAsync();

        var service = new BookLendingService(new BookLendingRepository(db), TimeProvider.System);
        var updated = await service.UpdateReturnAsync(
            receipt.Id, new UpdateBookReturnRequest(" revised receipt note "), default);

        Assert.True(updated.Succeeded);
        Assert.Equal("revised receipt note", updated.Value!.Note);
        Assert.Equal("revised receipt note", (await db.BookIssues.SingleAsync(item => item.Id == receipt.Id)).Note);
    }

    [Fact]
    public async Task DeleteReturnReceiptRestoresBooksAndReopensLoan()
    {
        await using var db = CreateDbContext();
        var bookId = Guid.NewGuid();
        var loan = new BookIssue("BORROW", "Returned", 1);
        var receipt = new BookIssue("RETURN", "Completed", 1, relatedIssueId: loan.Id);
        var bookItem = new BookItem(bookId, "receipt-delete-test", status: BookItemStatus.Available);
        db.BookIssues.AddRange(loan, receipt);
        db.BookIssueDetails.AddRange(
            new BookIssueDetail(loan.Id, bookItem.Id),
            new BookIssueDetail(receipt.Id, bookItem.Id));
        db.BookItems.Add(bookItem);
        await db.SaveChangesAsync();

        var service = new BookLendingService(new BookLendingRepository(db), TimeProvider.System);
        var deleted = await service.DeleteReturnAsync(receipt.Id, default);

        Assert.True(deleted.Succeeded);
        Assert.False(await db.BookIssues.AnyAsync(item => item.Id == receipt.Id));
        Assert.Equal("Borrowed", (await db.BookIssues.SingleAsync(item => item.Id == loan.Id)).Status);
        Assert.Equal(BookItemStatus.Borrowed, (await db.BookItems.SingleAsync()).Status);
        Assert.Single(await db.BookIssueDetails.Where(item => item.IssueId == loan.Id).ToListAsync());
    }

    private static LiBotDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new LiBotDbContext(options);
    }
}
