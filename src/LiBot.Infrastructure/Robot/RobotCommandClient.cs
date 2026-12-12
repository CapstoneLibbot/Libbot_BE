using System.Text.Json;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;

namespace LiBot.Infrastructure.Robot;

public sealed class RobotCommandClient(
    RobotMqttClient mqttClient) : IRobotCommandClient
{
    public async Task<JsonDocument> SendAsync<TRequest>(
        string execution_mode,
        TRequest request,
        CancellationToken cancellationToken = default,
        TimeSpan? responseTimeout = null)
    {
        try
        {
            return await mqttClient.SendAsync(execution_mode, request, cancellationToken, responseTimeout);
        }
        catch (TimeoutException exception)
        {
            throw new RobotCommandException(RobotCommandFailure.ResponseTimeout, exception.Message, exception);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new RobotCommandException(
                RobotCommandFailure.NetworkError,
                $"Unable to send an MQTT command to robot runtime '{execution_mode}'.",
                exception);
        }
    }
}
