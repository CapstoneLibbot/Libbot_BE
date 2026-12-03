namespace LiBot.Application.BookLending.Models;

public enum BookLendingFailure
{
    None,
    InvalidRequest,
    NotFound,
    Conflict
}

/// <summary>Application result kept independent of HTTP status codes.</summary>
public sealed record BookLendingResult<T>(
    BookLendingFailure Failure,
    T? Value = default,
    string? Message = null)
{
    public bool Succeeded => Failure == BookLendingFailure.None;

    public static BookLendingResult<T> Success(T value) => new(BookLendingFailure.None, value);
    public static BookLendingResult<T> Invalid(string message) =>
        new(BookLendingFailure.InvalidRequest, Message: message);
    public static BookLendingResult<T> NotFound(string message) =>
        new(BookLendingFailure.NotFound, Message: message);
    public static BookLendingResult<T> Conflict(string message) =>
        new(BookLendingFailure.Conflict, Message: message);
}
