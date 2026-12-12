using LiBot.Application.BookLending.Models;

namespace LiBot.Application.BookLending.Ports;

/// <summary>Use cases for borrowing, returning, and listing book loans.</summary>
public interface IBookLendingService
{
    Task<BookLoanListResponse> GetLoansAsync(
        string? status, int page, int pageSize, CancellationToken cancellationToken);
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
    Task<BookLendingResult<BookLoanResponse>> UpdateNoteAsync(
        Guid id,
        UpdateBookLoanNoteRequest request,
        CancellationToken cancellationToken);
    Task<BookLendingResult<BookLoanResponse>> CancelAsync(Guid id, CancellationToken cancellationToken);
    Task<BookReturnListResponse> GetReturnsAsync(int page, int pageSize, CancellationToken cancellationToken);
    Task<BookLendingResult<BookReturnResponse>> UpdateReturnAsync(
        Guid id, UpdateBookReturnRequest request, CancellationToken cancellationToken);
    Task<BookLendingResult<object>> DeleteReturnAsync(Guid id, CancellationToken cancellationToken);
}
