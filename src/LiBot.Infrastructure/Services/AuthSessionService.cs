using System.Data;
using System.Security.Cryptography;
using System.Text;
using LiBot.Application.Interfaces;
using LiBot.Application.Models.Authentication;
using LiBot.Domain.Identity;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Services;

public sealed class AuthSessionService(LiBotDbContext db) : IAuthSessionService
{
    public async Task<RefreshTokenIssue> IssueAsync(
        Guid accountId,
        DateTime createdAtUtc,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken)
    {
        var sessionId = Guid.NewGuid();
        var token = CreateToken();
        db.AuthSessions.Add(new AuthSession(
            sessionId,
            accountId,
            HashToken(token),
            createdAtUtc,
            expiresAtUtc));
        await db.SaveChangesAsync(cancellationToken);
        return new RefreshTokenIssue(sessionId, token, expiresAtUtc);
    }

    public async Task<RefreshTokenRotation?> RotateAsync(
        string refreshToken,
        DateTime nowUtc,
        DateTime newExpiresAtUtc,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return null;

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        var tokenHash = HashToken(refreshToken);
        var currentSession = await db.AuthSessions.SingleOrDefaultAsync(
            item => item.TokenHash == tokenHash,
            cancellationToken);
        if (currentSession is null
            || currentSession.RevokedAtUtc.HasValue
            || currentSession.ExpiresAtUtc <= nowUtc)
            return null;

        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == currentSession.AccountId, cancellationToken);
        var role = user?.Role?.Trim();
        if (user is null || !user.IsActive || string.IsNullOrWhiteSpace(role) || !AuthRoles.Supported.Contains(role))
        {
            currentSession.Revoke(nowUtc);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        var newSessionId = Guid.NewGuid();
        var nextToken = CreateToken();
        currentSession.Revoke(nowUtc, newSessionId);
        db.AuthSessions.Add(new AuthSession(
            newSessionId,
            user.Id,
            HashToken(nextToken),
            nowUtc,
            newExpiresAtUtc));

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var authenticatedUser = new AuthenticatedUser(user.Id, user.Email, user.Username, user.FullName, role);
        return new RefreshTokenRotation(newSessionId, authenticatedUser, nextToken, newExpiresAtUtc);
    }

    public async Task RevokeSessionAsync(
        Guid sessionId,
        DateTime revokedAtUtc,
        CancellationToken cancellationToken)
    {
        if (sessionId == Guid.Empty) return;
        var session = await db.AuthSessions.SingleOrDefaultAsync(item => item.Id == sessionId, cancellationToken);
        if (session is null || session.RevokedAtUtc.HasValue) return;
        session.Revoke(revokedAtUtc);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string CreateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
