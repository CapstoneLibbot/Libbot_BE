namespace LiBot.Infrastructure.Robot;

public static class RobotMqttTopics
{
    public const string Root = "libot/v1";

    private static string Prefix(string targetId) =>
        Guid.TryParse(targetId, out var robotId)
            ? $"{Root}/robots/{robotId:D}"
            : $"{Root}/{targetId}";

    public static string BackendCommand(string targetId) => $"{Prefix(targetId)}/backend/command";
    public static string RobotCommandReply(string targetId) => $"{Prefix(targetId)}/robot/command-reply";
    public static string RobotRpcRequest(string targetId) => $"{Prefix(targetId)}/robot/rpc-request";
    public static string BackendRpcReply(string targetId) => $"{Prefix(targetId)}/backend/rpc-reply";
    public static string RobotEvent(string targetId) => $"{Prefix(targetId)}/robot/event";
    public static string RobotTelemetry(string targetId) => $"{Prefix(targetId)}/robot/telemetry";
    public static string RobotMap(string targetId) => $"{Prefix(targetId)}/robot/map";
    public static string RobotStatus(string targetId) => $"{Prefix(targetId)}/robot/status";
    public static string RobotCamera(string targetId) => $"{Prefix(targetId)}/robot/camera";
}
