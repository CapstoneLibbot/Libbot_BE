using LiBot.Domain.Identity;

namespace LiBot.Application.Models.Authentication;

public sealed record AccountCreateRequest(
    string Email,
    string FullName,
    string Password,
    string Role,
    string? Username = null,
    string? Phone = null,
    string Status = nameof(UserStatus.Active));

public sealed record AccountUpdateRequest(
    string Email,
    string FullName,
    string Role,
    string? Username = null,
    string? Phone = null,
    string? Password = null,
    string? Status = null);

public sealed record AccountResponse(
    Guid Id,
    string Email,
    string FullName,
    string? Username,
    string? Role,
    string? Phone,
    string Status,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? LastLoginAtUtc);
