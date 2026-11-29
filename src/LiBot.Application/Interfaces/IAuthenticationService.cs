using LiBot.Application.Models.Authentication;

namespace LiBot.Application.Interfaces;

public interface IAuthenticationService
{
    Task<AuthenticatedUser?> AuthenticateAsync(
        string login,
        string password,
        CancellationToken cancellationToken);
}
