namespace LiBot.Infrastructure.Robot;

public static class RobotMqttTopics
{
    public const string Root = "libot/v1";

    public static string BackendCommand(string runtimeId) => $"{Root}/{runtimeId}/backend/command";
    public static string RobotCommandReply(string runtimeId) => $"{Root}/{runtimeId}/robot/command-reply";
    public static string RobotRpcRequest(string runtimeId) => $"{Root}/{runtimeId}/robot/rpc-request";
    public static string BackendRpcReply(string runtimeId) => $"{Root}/{runtimeId}/backend/rpc-reply";
    public static string RobotEvent(string runtimeId) => $"{Root}/{runtimeId}/robot/event";
    public static string RobotTelemetry(string runtimeId) => $"{Root}/{runtimeId}/robot/telemetry";
    public static string RobotMap(string runtimeId) => $"{Root}/{runtimeId}/robot/map";
    public static string RobotStatus(string runtimeId) => $"{Root}/{runtimeId}/robot/status";
    public static string RobotCamera(string runtimeId) => $"{Root}/{runtimeId}/robot/camera";
}
