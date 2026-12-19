using LiBot.Application.Models;

namespace LiBot.Application.Interfaces;

public interface IRobotSessionRegistry
{
    RobotSessionSnapshot? Get(Guid robotId);
    IReadOnlyList<RobotSessionSnapshot> GetAll();
    void MarkConfigSynced(Guid robotId);
    Task UpdateStatusAsync(Guid robotId, string status, CancellationToken cancellationToken = default);
    Task UpdateTelemetryAsync(Guid robotId, RobotTelemetryRequest telemetry, CancellationToken cancellationToken = default);
    Task UpdateMapAsync(Guid robotId, OccupancyGridDto map, CancellationToken cancellationToken = default);
    void Evict(Guid robotId);
}
