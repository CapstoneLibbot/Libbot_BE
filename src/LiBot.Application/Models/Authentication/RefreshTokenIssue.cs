namespace LiBot.Application.Models.Authentication;

public sealed record RefreshTokenIssue(Guid SessionId, string Token, DateTime ExpiresAtUtc);
