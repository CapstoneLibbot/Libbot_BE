namespace LiBot.Domain.Identity;

public sealed class AuthSession
{
    public Guid Id { get; private set; }
    public Guid AccountId { get; private set; }
    public string TokenHash { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public Guid? ReplacedBySessionId { get; private set; }

    private AuthSession() { }

    public AuthSession(
        Guid id,
        Guid accountId,
        string tokenHash,
        DateTime createdAtUtc,
        DateTime expiresAtUtc)
    {
        if (id == Guid.Empty) throw new ArgumentException("Session ID is required.", nameof(id));
        if (accountId == Guid.Empty) throw new ArgumentException("Account ID is required.", nameof(accountId));
        if (string.IsNullOrWhiteSpace(tokenHash)) throw new ArgumentException("Token hash is required.", nameof(tokenHash));
        if (expiresAtUtc <= createdAtUtc) throw new ArgumentException("Session expiry must be after creation.", nameof(expiresAtUtc));

        Id = id;
        AccountId = accountId;
        TokenHash = tokenHash;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public void Revoke(DateTime revokedAtUtc, Guid? replacedBySessionId = null)
    {
        if (RevokedAtUtc.HasValue) return;
        RevokedAtUtc = revokedAtUtc;
        ReplacedBySessionId = replacedBySessionId;
    }
}
