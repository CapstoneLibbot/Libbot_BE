using LiBot.Application.Models;

namespace LiBot.Application.Services.Robot;

public interface IRobotRuntimeEventPublisher
{
    Task PublishTelemetryUpdatedAsync(string execution_mode, RobotRuntimeResponse snapshot, RobotTelemetryRequest telemetry, CancellationToken cancellationToken);
    Task PublishMapUpdatedAsync(string execution_mode, OccupancyGridDto map, CancellationToken cancellationToken);
    Task PublishConnectionChangedAsync(string execution_mode, RobotRuntimeResponse snapshot, CancellationToken cancellationToken);
}
