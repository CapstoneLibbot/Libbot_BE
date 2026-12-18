namespace LiBot.Domain.Robot;

public class RobotCredential
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid RobotId { get; private set; }
    public string Type { get; private set; } = RobotCredentialTypes.MqttPassword;
    public string SecretHash { get; private set; } = string.Empty;
    public DateTime? RevokedAt { get; private set; }
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;

    public bool IsActive => RevokedAt is null;

    private RobotCredential() { }

    public RobotCredential(Guid robotId, string secretHash, string type = RobotCredentialTypes.MqttPassword)
    {
        if (robotId == Guid.Empty)
            throw new ArgumentException("Robot id is required.", nameof(robotId));
        if (string.IsNullOrWhiteSpace(secretHash))
            throw new ArgumentException("Secret hash is required.", nameof(secretHash));

        RobotId = robotId;
        Type = string.IsNullOrWhiteSpace(type) ? RobotCredentialTypes.MqttPassword : type.Trim().ToUpperInvariant();
        SecretHash = secretHash;
        CreatedAt = DateTime.UtcNow;
    }

    public void Revoke(DateTime? utcNow = null)
    {
        RevokedAt ??= utcNow ?? DateTime.UtcNow;
    }
}
