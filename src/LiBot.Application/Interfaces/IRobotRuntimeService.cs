using LiBot.Application.Models;

namespace LiBot.Application.Services.Robot;

public interface IRobotRuntimeService
{
    IReadOnlyList<RobotRuntimeResponse> GetAll();
    RobotRuntimeResponse? Get(string execution_mode);
    string? ValidateGuidanceStart(string execution_mode, string? armLeaseId);
    string? ValidateVoiceGuidanceStart(string execution_mode);
    ArmRuntimeResponse? Arm(string execution_mode);
    bool Disarm(string execution_mode);
    Task<bool> UpdateTelemetryAsync(string execution_mode, RobotTelemetryRequest telemetry, CancellationToken cancellationToken);
    Task<bool> UpdateMapAsync(string execution_mode, OccupancyGridDto map, CancellationToken cancellationToken);
    OccupancyGridDto? GetLatestMap(string execution_mode);
    Task<CommandResult> SendManualVelocityAsync(string execution_mode, ManualVelocityRequest request, CancellationToken cancellationToken);
    Task<CommandResult> StopManualAsync(string execution_mode, bool resumeNavigation, CancellationToken cancellationToken);
    Task<CommandResult> SetMappingAsync(string execution_mode, bool enabled, string? leaseId, CancellationToken cancellationToken);
    Task<CommandResult> SetAutonomousMappingAsync(string execution_mode, bool enabled, string? leaseId, CancellationToken cancellationToken);
    Task<CommandResult> SaveMapOnRobotAsync(string execution_mode, string fileStem, string? leaseId, CancellationToken cancellationToken);
    Task<CommandResult> StartNavigationModeAsync(
        string execution_mode,
        Guid mapId,
        string mapPath,
        IReadOnlyList<NavigationZonePolicy> zones,
        string? leaseId,
        CancellationToken cancellationToken);
    Task<CommandResult> UpdateNavigationZonesAsync(
        string execution_mode,
        Guid mapId,
        IReadOnlyList<NavigationZonePolicy> zones,
        CancellationToken cancellationToken);
    Task<CommandResult> StopNavigationModeAsync(string execution_mode, CancellationToken cancellationToken);
    Task<CommandResult> SetInitialPoseAsync(string execution_mode, InitialPoseRequest request, CancellationToken cancellationToken);
    Task<CommandResult> StartNavigationAsync(string execution_mode, NavigationGoalRequest request, CancellationToken cancellationToken);
    Task<CommandResult> CancelNavigationAsync(string execution_mode, string commandId, string? armLeaseId, CancellationToken cancellationToken);
}
