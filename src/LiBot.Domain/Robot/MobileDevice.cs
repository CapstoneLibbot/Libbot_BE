namespace LiBot.Domain.Robot;

public class MobileDevice
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid RobotId { get; private set; }
    public string? DeviceName { get; private set; }
    public string? SecretHash { get; private set; }
    public string? PairingCodeHash { get; private set; }
    public DateTime? PairingExpiresAtUtc { get; private set; }
    public DateTime? PairedAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; } = DateTime.UtcNow;

    public bool IsPaired =>
        RevokedAtUtc is null
        && PairedAtUtc is not null
        && !string.IsNullOrWhiteSpace(SecretHash);

    private MobileDevice() { }

    public static MobileDevice CreatePendingPairing(
        Guid robotId,
        string pairingCodeHash,
        DateTime expiresAtUtc)
    {
        if (robotId == Guid.Empty)
            throw new ArgumentException("Robot id is required.", nameof(robotId));
        if (string.IsNullOrWhiteSpace(pairingCodeHash))
            throw new ArgumentException("Pairing code hash is required.", nameof(pairingCodeHash));

        return new MobileDevice
        {
            Id = Guid.NewGuid(),
            RobotId = robotId,
            PairingCodeHash = pairingCodeHash,
            PairingExpiresAtUtc = expiresAtUtc,
            CreatedAtUtc = DateTime.UtcNow,
        };
    }

    public bool HasValidPairingCode(DateTime utcNow) =>
        RevokedAtUtc is null
        && !string.IsNullOrWhiteSpace(PairingCodeHash)
        && PairingExpiresAtUtc is not null
        && PairingExpiresAtUtc.Value > utcNow;

    public void RefreshPairingCode(string pairingCodeHash, DateTime expiresAtUtc)
    {
        if (string.IsNullOrWhiteSpace(pairingCodeHash))
            throw new ArgumentException("Pairing code hash is required.", nameof(pairingCodeHash));
        PairingCodeHash = pairingCodeHash;
        PairingExpiresAtUtc = expiresAtUtc;
        RevokedAtUtc = null;
    }

    public void CompletePairing(string secretHash, string? deviceName, DateTime? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(secretHash))
            throw new ArgumentException("Secret hash is required.", nameof(secretHash));

        var now = utcNow ?? DateTime.UtcNow;
        SecretHash = secretHash;
        DeviceName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim();
        PairingCodeHash = null;
        PairingExpiresAtUtc = null;
        PairedAtUtc = now;
        RevokedAtUtc = null;
    }

    public void Revoke(DateTime? utcNow = null)
    {
        RevokedAtUtc ??= utcNow ?? DateTime.UtcNow;
        PairingCodeHash = null;
        PairingExpiresAtUtc = null;
    }
}
