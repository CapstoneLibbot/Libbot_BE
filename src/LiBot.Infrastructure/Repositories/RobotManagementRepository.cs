using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Robot;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using RobotEntity = LiBot.Domain.Robot.Robot;

namespace LiBot.Infrastructure.Repositories;

public sealed class RobotManagementRepository(LiBotDbContext db) : IRobotManagementRepository
{
    public async Task<IReadOnlyList<(RobotEntity Robot, RobotModel Model)>> GetAllWithModelsAsync(
        string? provisioningState,
        CancellationToken cancellationToken)
    {
        var query = from r in db.Robots.AsNoTracking()
                    join m in db.RobotModels.AsNoTracking() on r.ModelId equals m.Id
                    select new { Robot = r, Model = m };

        if (!string.IsNullOrWhiteSpace(provisioningState))
        {
            var normalized = provisioningState.Trim().ToUpperInvariant();
            query = query.Where(x => x.Robot.ProvisioningState == normalized);
        }

        var rows = await query.OrderBy(x => x.Robot.Name).ToListAsync(cancellationToken);
        return rows.Select(x => (x.Robot, x.Model)).ToList();
    }

    public async Task<(RobotEntity Robot, RobotModel Model)?> GetWithModelAsync(
        Guid robotId,
        CancellationToken cancellationToken)
    {
        var row = await (from r in db.Robots.AsNoTracking()
                         join m in db.RobotModels.AsNoTracking() on r.ModelId equals m.Id
                         where r.Id == robotId
                         select new { Robot = r, Model = m }).FirstOrDefaultAsync(cancellationToken);

        return row is null ? null : (row.Robot, row.Model);
    }

    public Task<RobotEntity?> GetRobotForUpdateAsync(Guid robotId, CancellationToken cancellationToken) =>
        db.Robots.FirstOrDefaultAsync(r => r.Id == robotId, cancellationToken);

    public Task<RobotModel?> GetActiveModelAsync(Guid modelId, CancellationToken cancellationToken) =>
        db.RobotModels.AsNoTracking().FirstOrDefaultAsync(m => m.Id == modelId && m.IsActive, cancellationToken);

    public Task<RobotModel?> GetModelByIdAsync(Guid modelId, CancellationToken cancellationToken) =>
        db.RobotModels.AsNoTracking().FirstOrDefaultAsync(m => m.Id == modelId, cancellationToken);

    public Task<bool> ExistsBySerialAsync(string normalizedSerial, CancellationToken cancellationToken) =>
        db.Robots.AsNoTracking().AnyAsync(r => r.SerialNumber == normalizedSerial, cancellationToken);

    public async Task<IReadOnlyList<string>> GetSerialNumbersByPrefixAsync(string prefix, CancellationToken cancellationToken) =>
        await db.Robots.AsNoTracking()
            .Where(r => r.SerialNumber.StartsWith(prefix))
            .Select(r => r.SerialNumber)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<RobotCredential>> GetActiveCredentialsAsync(
        Guid robotId,
        bool tracking,
        CancellationToken cancellationToken)
    {
        var query = tracking ? db.RobotCredentials : db.RobotCredentials.AsNoTracking();
        return await query
            .Where(c => c.RobotId == robotId && c.RevokedAt == null && c.Type == RobotCredentialTypes.MqttPassword)
            .ToListAsync(cancellationToken);
    }

    public async Task<DeviceMapConfig?> GetDesiredMapConfigAsync(Guid mapId, CancellationToken cancellationToken)
    {
        var map = await db.Maps.AsNoTracking().FirstOrDefaultAsync(m => m.Id == mapId, cancellationToken);
        if (map is null)
            return null;

        var zones = await db.Zones.AsNoTracking()
            .Where(z => z.MapId == map.Id && z.IsActive)
            .Select(z => new DeviceZoneConfig(z.Id, z.Name, z.ZoneType, z.MaxSpeed, z.MinX, z.MinY, z.MaxX, z.MaxY))
            .ToListAsync(cancellationToken);

        var endpoints = await db.Endpoints.AsNoTracking()
            .Where(e => e.MapId == map.Id && e.IsActive)
            .Select(e => new DeviceEndpointConfig(e.Id, e.Name, e.EndpointType, e.PositionX, e.PositionY, e.Theta))
            .ToListAsync(cancellationToken);

        return new DeviceMapConfig(
            map.Id,
            map.FloorId,
            map.ChecksumSha256,
            map.ZonesChecksum,
            $"/api/maps/{map.Id:D}/files",
            zones,
            endpoints);
    }

    public async Task AddRobotAsync(RobotEntity robot, CancellationToken cancellationToken) =>
        await db.Robots.AddAsync(robot, cancellationToken);

    public async Task AddCredentialAsync(RobotCredential credential, CancellationToken cancellationToken) =>
        await db.RobotCredentials.AddAsync(credential, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken) =>
        db.SaveChangesAsync(cancellationToken);

    public Task<RobotEntity?> GetRobotByIdAsync(Guid robotId, bool tracking, CancellationToken cancellationToken)
    {
        var robots = tracking ? db.Robots : db.Robots.AsNoTracking();
        return robots.FirstOrDefaultAsync(r => r.Id == robotId, cancellationToken);
    }

    public Task<bool> HasRunningJobAsync(Guid robotId, CancellationToken cancellationToken) =>
        db.Jobs.AsNoTracking().AnyAsync(j => j.RobotId == robotId && j.Status == "Running", cancellationToken);
}
