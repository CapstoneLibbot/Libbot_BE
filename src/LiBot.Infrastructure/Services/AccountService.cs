using LiBot.Application.Interfaces;
using LiBot.Application.Models.Authentication;
using LiBot.Domain.Identity;
using LiBot.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace LiBot.Infrastructure.Services;

public sealed class AccountService(
    LiBotDbContext db,
    IPasswordHasher<User> passwordHasher) : IAccountService
{
    public async Task<AccountListResponse> GetAllAsync(
        AccountQuery query,
        CancellationToken cancellationToken)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var normalizedSearch = query.Search?.Trim();
        var normalizedRole = string.IsNullOrWhiteSpace(query.Role)
            ? null
            : AuthRoles.Supported.First(role =>
                string.Equals(role, query.Role.Trim(), StringComparison.OrdinalIgnoreCase));
        var normalizedStatus = query.Status?.Trim();

        var usersQuery = db.Users.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(normalizedSearch))
            usersQuery = usersQuery.Where(user =>
                user.Email.Contains(normalizedSearch)
                || (user.Username != null && user.Username.Contains(normalizedSearch))
                || user.FullName.Contains(normalizedSearch));
        if (!string.IsNullOrWhiteSpace(normalizedRole))
            usersQuery = usersQuery.Where(user => user.Role == normalizedRole);
        if (!string.IsNullOrWhiteSpace(normalizedStatus)
            && Enum.TryParse<UserStatus>(normalizedStatus, true, out var status))
            usersQuery = usersQuery.Where(user => user.Status == status);

        var descending = string.Equals(query.SortOrder, "desc", StringComparison.OrdinalIgnoreCase);
        usersQuery = query.SortBy.ToLowerInvariant() switch
        {
            "fullname" => descending ? usersQuery.OrderByDescending(user => user.FullName) : usersQuery.OrderBy(user => user.FullName),
            "username" => descending ? usersQuery.OrderByDescending(user => user.Username) : usersQuery.OrderBy(user => user.Username),
            "role" => descending ? usersQuery.OrderByDescending(user => user.Role) : usersQuery.OrderBy(user => user.Role),
            "status" => descending ? usersQuery.OrderByDescending(user => user.Status) : usersQuery.OrderBy(user => user.Status),
            "created" or "createdatutc" => descending ? usersQuery.OrderByDescending(user => user.CreatedAtUtc) : usersQuery.OrderBy(user => user.CreatedAtUtc),
            _ => descending ? usersQuery.OrderByDescending(user => user.Email) : usersQuery.OrderBy(user => user.Email)
        };

        var totalCount = await usersQuery.CountAsync(cancellationToken);
        var users = await usersQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return new AccountListResponse(
            users.Select(ToResponse).ToList(), page, pageSize, totalCount,
            (int)Math.Ceiling(totalCount / (double)pageSize),
            query.SortBy.ToLowerInvariant(), descending ? "desc" : "asc");
    }

    public async Task<AccountResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        return user is null ? null : ToResponse(user);
    }

    public async Task<AccountResponse> CreateAsync(
        AccountCreateRequest request,
        CancellationToken cancellationToken)
    {
        ValidateRequest(request.Email, request.FullName, request.Password, request.Role, null);
        await EnsureUniqueAsync(request.Email, request.Username, null, cancellationToken);

        var user = new User(request.Email, request.FullName, request.Username, null,
            NormalizeRole(request.Role), request.Phone);
        user.UpdatePasswordHash(passwordHasher.HashPassword(user, request.Password));
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
        return ToResponse(user);
    }

    public async Task<AccountResponse?> UpdateAsync(
        Guid id,
        AccountUpdateRequest request,
        CancellationToken cancellationToken)
    {
        ValidateRequest(request.Email, request.FullName, request.Password, request.Role, request.Status,
            passwordRequired: false);
        var user = await db.Users.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (user is null) return null;

        await EnsureUniqueAsync(request.Email, request.Username, id, cancellationToken);
        user.UpdateProfile(request.Email, request.FullName, request.Username,
            NormalizeRole(request.Role), request.Phone,
            request.Status is null ? user.Status : ParseStatus(request.Status));
        if (!string.IsNullOrWhiteSpace(request.Password))
            user.UpdatePasswordHash(passwordHasher.HashPassword(user, request.Password));

        await db.SaveChangesAsync(cancellationToken);
        return ToResponse(user);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var user = await db.Users.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (user is null) return false;
        db.Users.Remove(user);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task EnsureUniqueAsync(
        string email,
        string? username,
        Guid? excludingId,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = email.Trim();
        var emailExists = await db.Users.AnyAsync(user =>
            user.Email == normalizedEmail && user.Id != excludingId, cancellationToken);
        if (emailExists) throw new InvalidOperationException("Email đã được sử dụng.");

        if (!string.IsNullOrWhiteSpace(username))
        {
            var normalizedUsername = username.Trim();
            var usernameExists = await db.Users.AnyAsync(user =>
                user.Username == normalizedUsername && user.Id != excludingId, cancellationToken);
            if (usernameExists) throw new InvalidOperationException("Tên đăng nhập đã được sử dụng.");
        }
    }

    private static void ValidateRequest(
        string email,
        string fullName,
        string? password,
        string role,
        string? status,
        bool passwordRequired = true)
    {
        if (string.IsNullOrWhiteSpace(email)) throw new ArgumentException("Email là bắt buộc.");
        if (!new EmailAddressAttribute().IsValid(email.Trim()))
            throw new ArgumentException("Email không đúng định dạng.");
        if (string.IsNullOrWhiteSpace(fullName)) throw new ArgumentException("Họ tên là bắt buộc.");
        if (passwordRequired && string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("Mật khẩu là bắt buộc.");
        if (!string.IsNullOrWhiteSpace(password) && password.Length < 8)
            throw new ArgumentException("Mật khẩu phải có ít nhất 8 ký tự.");
        _ = NormalizeRole(role);
        if (status is not null) _ = ParseStatus(status);
    }

    private static string NormalizeRole(string role)
    {
        var normalized = role.Trim();
        var valid = AuthRoles.Supported.FirstOrDefault(item =>
            string.Equals(item, normalized, StringComparison.OrdinalIgnoreCase));
        return valid ?? throw new ArgumentException("Role phải là Admin, Librarian, Reader hoặc Robot.");
    }

    private static UserStatus ParseStatus(string status) =>
        Enum.TryParse<UserStatus>(status, true, out var parsed)
            ? parsed
            : throw new ArgumentException("Status phải là Active, Inactive hoặc Locked.");

    private static AccountResponse ToResponse(User user) => new(
        user.Id, user.Email, user.FullName, user.Username, user.Role, user.Phone,
        user.Status.ToString(), user.CreatedAtUtc, user.UpdatedAtUtc, user.LastLoginAtUtc);
}
