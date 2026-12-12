namespace LiBot.Infrastructure.Robot;

public static class RobotMqttTopics
{
    public const string Root = "libot/v1";

    public static string BackendCommand(string execution_mode) => $"{Root}/{execution_mode}/backend/command";
    public static string RobotCommandReply(string execution_mode) => $"{Root}/{execution_mode}/robot/command-reply";
    public static string RobotRpcRequest(string execution_mode) => $"{Root}/{execution_mode}/robot/rpc-request";
    public static string BackendRpcReply(string execution_mode) => $"{Root}/{execution_mode}/backend/rpc-reply";
    public static string RobotEvent(string execution_mode) => $"{Root}/{execution_mode}/robot/event";
    public static string RobotTelemetry(string execution_mode) => $"{Root}/{execution_mode}/robot/telemetry";
    public static string RobotMap(string execution_mode) => $"{Root}/{execution_mode}/robot/map";
    public static string RobotStatus(string execution_mode) => $"{Root}/{execution_mode}/robot/status";
    public static string RobotCamera(string execution_mode) => $"{Root}/{execution_mode}/robot/camera";
}
