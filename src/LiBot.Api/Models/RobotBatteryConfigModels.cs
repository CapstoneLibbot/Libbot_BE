using System.ComponentModel.DataAnnotations;

namespace LiBot.Api.Models;

public sealed class RobotBatteryConfigCreateRequest
{
    public Guid AccountId { get; init; }
    public Guid RobotId { get; init; }

    [Range(0, 100)]
    public double BatteryThreshold { get; init; }
}

public sealed record RobotBatteryConfigResponse(
    Guid Id,
    Guid AccountId,
    Guid RobotId,
    double BatteryThreshold,
    bool IsActive);
