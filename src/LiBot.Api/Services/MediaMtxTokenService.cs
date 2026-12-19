using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace LiBot.Api.Services;

public sealed class MediaMtxTokenService
{
    private sealed record StreamGrant(Guid RobotId, DateTime ExpiresAtUtc);
    private readonly ConcurrentDictionary<string, StreamGrant> _tokens = new();

    public (string Token, DateTime ExpiresAtUtc) IssueToken(Guid robotId, TimeSpan? ttl = null)
    {
        PruneExpired();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var expiresAt = DateTime.UtcNow.Add(ttl ?? TimeSpan.FromMinutes(10));
        _tokens[token] = new StreamGrant(robotId, expiresAt);
        return (token, expiresAt);
    }

    public bool ValidateReadToken(string? token, Guid robotId)
    {
        if (string.IsNullOrWhiteSpace(token))
            return false;

        if (!_tokens.TryGetValue(token.Trim(), out var grant))
            return false;

        if (grant.ExpiresAtUtc < DateTime.UtcNow)
        {
            _tokens.TryRemove(token.Trim(), out _);
            return false;
        }

        return grant.RobotId == robotId;
    }

    private void PruneExpired()
    {
        var now = DateTime.UtcNow;
        foreach (var (key, value) in _tokens)
        {
            if (value.ExpiresAtUtc < now)
                _tokens.TryRemove(key, out _);
        }
    }
}
