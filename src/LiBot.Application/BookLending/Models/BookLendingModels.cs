namespace LiBot.Application.BookLending.Models;

public sealed record BorrowBooksRequest(
    IReadOnlyList<Guid>? BookItemIds,
    string? Note = null);

public sealed record ReturnBooksRequest(
    IReadOnlyList<Guid>? BookItemIds = null,
    string? Note = null);

public sealed record UpdateBookLoanStatusRequest(string Status);

public sealed record UpdateBookLoanNoteRequest(string? Note);

public sealed record UpdateBookReturnRequest(string? Note);

public sealed record BookLoanListResponse(
    IReadOnlyList<BookLoanResponse> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);

public sealed record BookReturnListResponse(
    IReadOnlyList<BookReturnResponse> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);

public sealed record BookLoanItemResponse(
    Guid BookItemId,
    Guid BookId,
    string Barcode,
    string Status,
    Guid? ExpectedShelfLevelId,
    Guid? CurrentShelfLevelId,
    string? Note = null);

public sealed record BookLoanResponse(
    Guid Id,
    string IssueType,
    string Status,
    DateOnly? IssueDate,
    int Total,
    string? Note,
    IReadOnlyList<BookLoanItemResponse> Items,
    Guid? ReturnReceiptId = null);

public sealed record BookReturnResponse(
    Guid Id,
    Guid? RelatedIssueId,
    string ReceiptType,
    string Status,
    DateOnly? ReceivedDate,
    int Total,
    string? Note,
    IReadOnlyList<Guid> BookItemIds,
    IReadOnlyList<BookReturnItemResponse>? Items = null);

public sealed record BookItemLoanCandidateResponse(
    Guid BookItemId,
    Guid BookId,
    string Barcode,
    string Status,
    Guid? ExpectedShelfLevelId,
    Guid? CurrentShelfLevelId);

public sealed record BookReturnItemResponse(Guid BookItemId, string? Note);
