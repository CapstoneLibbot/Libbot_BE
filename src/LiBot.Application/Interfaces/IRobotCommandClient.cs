using System.Text.Json;

namespace LiBot.Application.Interfaces;

public interface IRobotCommandClient
{
    Task<JsonDocument> SendAsync<TRequest>(
        string runtimeId,
        TRequest request,
        CancellationToken cancellationToken = default,
        TimeSpan? responseTimeout = null);

    Task PublishCommandAsync<TPayload>(
        Guid robotId,
        string commandType,
        TPayload payload,
        int ttlSeconds = 30,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
}
