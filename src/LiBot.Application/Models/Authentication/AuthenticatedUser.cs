namespace LiBot.Application.Models.Authentication;

public sealed record AuthenticatedUser(
    Guid Id,
    string Email,
    string? Username,
    string FullName,
    string Role);
