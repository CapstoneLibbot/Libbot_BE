using System.Text.Json.Serialization;
using LiBot.Domain.Enums;

namespace LiBot.Application.Models.Authentication;

public sealed record AccountCreateRequest(
    string Email,
    string FullName,
    string Password,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] Role Role,
    string? Username = null,
    string? Phone = null,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] AccountStatus Status = AccountStatus.Active);

public sealed record AccountUpdateRequest(
    string Email,
    string FullName,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] Role Role,
    string? Username = null,
    string? Phone = null,
    string? Password = null,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] AccountStatus? Status = null);

public sealed record AccountProfileUpdateRequest(
    string Email,
    string FullName,
    string? Username = null,
    string? Phone = null);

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
