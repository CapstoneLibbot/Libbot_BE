using LiBot.Application.Interfaces;
using LiBot.Application.Models.Authentication;
using LiBot.Domain.Identity;
using LiBot.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Services;

public sealed class AuthenticationService(
    LiBotDbContext db,
    IPasswordHasher<User> passwordHasher) : IAuthenticationService
{
    public async Task CreateSessionAsync(
        Guid sessionId,
        Guid accountId,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken)
    {
        db.AuthSessions.Add(new AuthSession(sessionId, accountId, DateTime.UtcNow, expiresAtUtc));
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<bool> IsSessionValidAsync(
        Guid sessionId,
        Guid accountId,
        CancellationToken cancellationToken) => db.AuthSessions.AsNoTracking().AnyAsync(session =>
            session.Id == sessionId
            && session.AccountId == accountId
            && session.RevokedAtUtc == null
            && session.ExpiresAtUtc > DateTime.UtcNow
            && db.Users.Any(user => user.Id == accountId && user.Status == UserStatus.Active),
            cancellationToken);

    public async Task<bool> RevokeSessionAsync(
        Guid sessionId,
        Guid accountId,
        CancellationToken cancellationToken)
    {
        var session = await db.AuthSessions.FirstOrDefaultAsync(item =>
            item.Id == sessionId && item.AccountId == accountId, cancellationToken);
        if (session is null || session.RevokedAtUtc is not null) return false;
        session.Revoke(DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<AuthenticationResult> AuthenticateAsync(
        string emailOrUsername,
        string password,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(emailOrUsername) || string.IsNullOrWhiteSpace(password))
            return new(null, AuthenticationFailureReason.AccountNotFound);

        var normalizedLogin = emailOrUsername.Trim();
        var user = await db.Users.FirstOrDefaultAsync(item =>
            item.Email == normalizedLogin || item.Username == normalizedLogin,
            cancellationToken);
        if (user is null)
            return new(null, AuthenticationFailureReason.AccountNotFound);
        if (!user.IsActive)
            return new(null, AuthenticationFailureReason.InactiveAccount);
        if (string.IsNullOrWhiteSpace(user.PasswordHash))
            return new(null, AuthenticationFailureReason.PasswordNotConfigured);

        var verification = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
            return new(null, AuthenticationFailureReason.IncorrectPassword);

        var role = user.Role?.Trim();
        if (string.IsNullOrWhiteSpace(role) || !AuthRoles.Supported.Contains(role))
            return new(null, AuthenticationFailureReason.UnsupportedRole);

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            // Keep the current hash format compatible while upgrading old hashes on login.
            user.UpdatePasswordHash(passwordHasher.HashPassword(user, password));
        }

        user.RecordLogin();
        await db.SaveChangesAsync(cancellationToken);
        return new(new AuthenticatedUser(user.Id, user.Email, user.Username, user.FullName, role),
            AuthenticationFailureReason.None);
    }

}
