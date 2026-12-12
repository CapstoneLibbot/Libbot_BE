using System.Text.Json;

namespace LiBot.Application.Interfaces;

public interface IRobotMqttRpcDispatcher
{
    Task<RobotMqttRpcResult> DispatchAsync(
        string execution_mode,
        string operation,
        JsonElement payload,
        CancellationToken cancellationToken);
}

public sealed record RobotMqttRpcResult(int StatusCode, JsonElement? Payload, string? Error = null)
{
    public bool Succeeded => StatusCode is >= 200 and < 300;
}
