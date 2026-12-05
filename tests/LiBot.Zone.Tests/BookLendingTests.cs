using LiBot.Application.BookLending.Models;
using LiBot.Application.BookLending.UseCases;
using LiBot.Domain.Enums;
using LiBot.Domain.Inventory;
using LiBot.Domain.Library;
using LiBot.Infrastructure.Persistence;
using LiBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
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

    private static LiBotDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new LiBotDbContext(options);
    }
}
