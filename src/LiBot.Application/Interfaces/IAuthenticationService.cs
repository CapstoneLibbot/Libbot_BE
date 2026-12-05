using LiBot.Application.Models.Authentication;

namespace LiBot.Application.Interfaces;

public interface IAuthenticationService
{
    Task<AuthenticationResult> AuthenticateAsync(
        string emailOrUsername,
        string password,
        CancellationToken cancellationToken);
    Task CreateSessionAsync(Guid sessionId, Guid accountId, DateTime expiresAtUtc, CancellationToken cancellationToken);
    Task<bool> IsSessionValidAsync(Guid sessionId, Guid accountId, CancellationToken cancellationToken);
    Task<bool> RevokeSessionAsync(Guid sessionId, Guid accountId, CancellationToken cancellationToken);
}
