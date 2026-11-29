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
    public async Task<AuthenticatedUser?> AuthenticateAsync(
        string login,
        string password,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(password))
            return null;

        var normalizedLogin = login.Trim();
        var user = await db.Users.FirstOrDefaultAsync(item =>
            item.Email == normalizedLogin || item.Username == normalizedLogin,
            cancellationToken);
        if (user is null || !user.IsActive || string.IsNullOrWhiteSpace(user.PasswordHash))
            return null;

        var verification = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
            return null;

        var role = user.Role?.Trim();
        if (string.IsNullOrWhiteSpace(role) || !AuthRoles.Supported.Contains(role))
            return null;

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            // Keep the current hash format compatible while upgrading old hashes on login.
            user.UpdatePasswordHash(passwordHasher.HashPassword(user, password));
        }

        user.RecordLogin();
        await db.SaveChangesAsync(cancellationToken);
        return new AuthenticatedUser(user.Id, user.Email, user.Username, user.FullName, role);
    }
}
