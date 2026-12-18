namespace LiBot.Domain.Robot;

public static class RobotProvisioningStates
{
    public const string Registered = "REGISTERED";
    public const string Active = "ACTIVE";
    public const string Decommissioned = "DECOMMISSIONED";

    public static bool IsValid(string? value) => value is Registered or Active or Decommissioned;
}

public static class RobotConnectionStates
{
    public const string Offline = "OFFLINE";
    public const string Online = "ONLINE";

    public static bool IsValid(string? value) => value is Offline or Online;
}

public static class RobotLocalizationStates
{
    public const string Unlocalized = "UNLOCALIZED";
    public const string Localizing = "LOCALIZING";
    public const string Localized = "LOCALIZED";

    public static bool IsValid(string? value) => value is Unlocalized or Localizing or Localized;
}

public static class RobotCredentialTypes
{
    public const string MqttPassword = "MQTT_PASSWORD";
}
