using LiBot.Application.BookLending.Models;

namespace LiBot.Application.BookLending.Ports;

/// <summary>Use cases for borrowing, returning, and listing book loans.</summary>
public interface IBookLendingService
{
    Task<IReadOnlyList<BookLoanResponse>> GetLoansAsync(string? status, CancellationToken cancellationToken);
    Task<BookLendingResult<BookLoanResponse>> GetLoanAsync(Guid id, CancellationToken cancellationToken);
    Task<BookLendingResult<BookLoanResponse>> BorrowAsync(
        BorrowBooksRequest request,
        CancellationToken cancellationToken);
    Task<BookLendingResult<BookLoanResponse>> ReturnAsync(
        Guid id,
        ReturnBooksRequest? request,
        CancellationToken cancellationToken);
    Task<BookLendingResult<BookLoanResponse>> UpdateStatusAsync(
        Guid id,
        UpdateBookLoanStatusRequest request,
        CancellationToken cancellationToken);
    Task<BookLendingResult<BookLoanResponse>> CancelAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<BookReturnResponse>> GetReturnsAsync(CancellationToken cancellationToken);
}
