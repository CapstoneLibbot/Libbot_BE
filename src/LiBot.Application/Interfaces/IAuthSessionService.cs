using LiBot.Application.Models.Authentication;

namespace LiBot.Application.Interfaces;

public interface IAuthSessionService
{
    Task<RefreshTokenIssue> IssueAsync(
        Guid accountId,
        DateTime createdAtUtc,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken);

    Task<RefreshTokenRotation?> RotateAsync(
        string refreshToken,
        DateTime nowUtc,
        DateTime newExpiresAtUtc,
        CancellationToken cancellationToken);

    Task RevokeSessionAsync(Guid sessionId, DateTime revokedAtUtc, CancellationToken cancellationToken);
}
