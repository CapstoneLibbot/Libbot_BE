using LiBot.Application.Models;

namespace LiBot.Application.Interfaces;

public interface IRobotTelemetryUpdatedHandler
{
    Task OnTelemetryUpdatedAsync(string execution_mode, RobotTelemetryRequest telemetry);
}
