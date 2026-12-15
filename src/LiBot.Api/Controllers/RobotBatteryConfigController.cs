using System.Data;
using LiBot.Api.Authentication;
using LiBot.Api.Models;
using LiBot.Domain.Robot;
using LiBot.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Api.Controllers;

[ApiController]
[Route("api/robot-battery-configs")]
[Authorize(Policy = AuthPolicies.LibraryManagement)]
public sealed class RobotBatteryConfigController(LiBotDbContext db) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<RobotBatteryConfigResponse>> Create(
        [FromBody] RobotBatteryConfigCreateRequest request,
        CancellationToken cancellationToken)
    {
        if (request.AccountId == Guid.Empty || request.RobotId == Guid.Empty)
            return BadRequest("AccountId và RobotId không được để trống.");

        if (!double.IsFinite(request.BatteryThreshold) ||
            request.BatteryThreshold is < 0 or > 100)
            return BadRequest("BatteryThreshold phải nằm trong khoảng từ 0 đến 100.");

        if (!await db.Users.AnyAsync(user => user.Id == request.AccountId, cancellationToken))
            return NotFound("Không tìm thấy tài khoản.");

        if (!await db.Robots.AnyAsync(robot => robot.Id == request.RobotId, cancellationToken))
            return NotFound("Không tìm thấy robot.");

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);

        await db.Database.ExecuteSqlRawAsync(
            "UPDATE dbo.CONFIG_BATTERY_ROBOT WITH (TABLOCKX) SET [is_active] = 0",
            cancellationToken);

        var config = new ConfigBatteryRobot(
            request.AccountId,
            request.RobotId,
            request.BatteryThreshold);
        db.BatteryRobotConfigs.Add(config);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var response = ToResponse(config);
        return CreatedAtAction(nameof(GetById), new { id = config.Id }, response);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<RobotBatteryConfigResponse>> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        var config = await db.BatteryRobotConfigs
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

        return config is null ? NotFound() : Ok(ToResponse(config));
    }

    [HttpGet("active")]
    public async Task<ActionResult<RobotBatteryConfigResponse>> GetActive(
        CancellationToken cancellationToken)
    {
        var config = await db.BatteryRobotConfigs
            .AsNoTracking()
            .Where(item => item.IsActive)
            .OrderByDescending(item => item.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        return config is null ? NoContent() : Ok(ToResponse(config));
    }

    private static RobotBatteryConfigResponse ToResponse(ConfigBatteryRobot config) =>
        new(config.Id, config.AccountId, config.RobotId, config.BatteryThreshold, config.IsActive);
}
