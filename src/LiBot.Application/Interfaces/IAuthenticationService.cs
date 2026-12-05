using LiBot.Application.Models.Authentication;

namespace LiBot.Application.Interfaces;

public interface IAuthenticationService
{
    Task<AuthenticationResult> AuthenticateAsync(
        string emailOrUsername,
        string password,
        CancellationToken cancellationToken);
}
