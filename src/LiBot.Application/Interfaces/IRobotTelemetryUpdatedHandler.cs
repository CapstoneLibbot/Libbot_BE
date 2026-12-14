using LiBot.Application.Models;

namespace LiBot.Application.Interfaces;

public interface IRobotTelemetryUpdatedHandler
{
    Task OnTelemetryUpdatedAsync(string runtimeId, RobotTelemetryRequest telemetry);
}
