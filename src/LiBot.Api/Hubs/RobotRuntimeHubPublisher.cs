using LiBot.Application.Models;
using LiBot.Application.Services.Robot;
using Microsoft.AspNetCore.SignalR;

namespace LiBot.Api.Hubs;

public sealed class RobotRuntimeHubPublisher(IHubContext<RobotHub> hub) : IRobotRuntimeEventPublisher
{
    public async Task PublishTelemetryUpdatedAsync(
        string execution_mode,
        RobotRuntimeResponse snapshot,
        RobotTelemetryRequest telemetry,
        CancellationToken cancellationToken)
    {
        var clients = hub.Clients.Group(RobotHub.RuntimeGroup(execution_mode));
        await clients.SendAsync("RobotTelemetryUpdated", snapshot, cancellationToken);
        await clients.SendAsync(
            "RobotPositionUpdated",
            new { robotId = execution_mode, telemetry.Pose.X, telemetry.Pose.Y, telemetry.Pose.Yaw },
            cancellationToken);
        await clients.SendAsync(
            "NavigationStatusChanged",
            new { execution_mode = execution_mode, telemetry.NavigationState, telemetry.ActiveGoalId, telemetry.Error },
            cancellationToken);
        if (telemetry.PlannedPath is { Count: > 0 })
        {
            await clients.SendAsync(
                "PlannedPathUpdated",
                new { execution_mode = execution_mode, points = telemetry.PlannedPath },
                cancellationToken);
        }
    }

    public Task PublishMapUpdatedAsync(string execution_mode, OccupancyGridDto map, CancellationToken cancellationToken) =>
        hub.Clients.Group(RobotHub.RuntimeGroup(execution_mode))
            .SendAsync("RobotMapUpdated", map, cancellationToken);

    public Task PublishConnectionChangedAsync(
        string execution_mode,
        RobotRuntimeResponse snapshot,
        CancellationToken cancellationToken) =>
        hub.Clients.Group(RobotHub.RuntimeGroup(execution_mode))
            .SendAsync("RuntimeConnectionChanged", snapshot, cancellationToken);
}
