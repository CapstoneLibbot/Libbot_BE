namespace LiBot.Application.Models.Authentication;

public sealed record RefreshTokenRotation(
    Guid SessionId,
    AuthenticatedUser User,
    string RefreshToken,
    DateTime RefreshTokenExpiresAtUtc);
