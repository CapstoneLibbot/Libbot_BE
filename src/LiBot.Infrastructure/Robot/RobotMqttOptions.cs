namespace LiBot.Infrastructure.Robot;

public sealed class RobotMqttOptions
{
    public const string SectionName = "RobotMqtt";
    public const int MaximumCommandTimeoutSeconds = 86_400;

    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8883;
    public bool UseTls { get; set; } = true;
    public string CaCertificatePath { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string ClientId { get; set; } = "libot-backend";
    public int ReconnectDelaySeconds { get; set; } = 3;
    public int CommandTimeoutSeconds { get; set; } = 120;
    public string InternalApiBaseUrl { get; set; } = "http://127.0.0.1:5205";
}
