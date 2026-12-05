namespace LiBot.Domain.Identity;

public sealed class AuthSession
{
    public Guid Id { get; private set; }
    public Guid AccountId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }

    private AuthSession() { }

    public AuthSession(Guid id, Guid accountId, DateTime createdAtUtc, DateTime expiresAtUtc)
    {
        if (id == Guid.Empty) throw new ArgumentException("Session ID is required.", nameof(id));
        if (accountId == Guid.Empty) throw new ArgumentException("Account ID is required.", nameof(accountId));
        if (expiresAtUtc <= createdAtUtc) throw new ArgumentException("Session expiry must be after creation.", nameof(expiresAtUtc));

        Id = id;
        AccountId = accountId;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public void Revoke(DateTime revokedAtUtc)
    {
        RevokedAtUtc ??= revokedAtUtc;
    }
}
