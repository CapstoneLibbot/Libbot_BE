using LiBot.Application.Models;
using LiBot.Domain.Robot;

namespace LiBot.Application.Models;

public sealed record RobotSessionSnapshot(
    Guid RobotId,
    string ProvisioningState,
    string ConnectionState,
    string LocalizationState,
    Guid? DesiredActiveMapId,
    Guid? ReportedActiveMapId,
    bool HasSyncedConfig,
    bool NavigationReady,
    bool MappingActive,
    bool NavigationActive,
    bool IsCharging,
    double? BatteryPct,
    DateTime? LastSeenAtUtc,
    RobotTelemetryRequest? LatestTelemetry,
    RobotEffectiveParams? EffectiveParams = null);
