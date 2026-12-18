using LiBot.Application.Interfaces;
using LiBot.Domain.Robot;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class RobotModelRepository(LiBotDbContext db) : IRobotModelRepository
{
    public async Task<IReadOnlyList<RobotModel>> GetAllAsync(bool includeInactive, CancellationToken cancellationToken)
    {
        var query = db.RobotModels.AsNoTracking();
        if (!includeInactive)
            query = query.Where(m => m.IsActive);

        return await query.OrderBy(m => m.Code).ToListAsync(cancellationToken);
    }

    public Task<RobotModel?> GetByIdAsync(Guid id, bool tracking, CancellationToken cancellationToken)
    {
        var query = tracking ? db.RobotModels : db.RobotModels.AsNoTracking();
        return query.FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
    }

    public Task<bool> ExistsByCodeAsync(string normalizedCode, Guid? excludeId, CancellationToken cancellationToken)
    {
        var query = db.RobotModels.AsNoTracking().Where(m => m.Code == normalizedCode);
        if (excludeId is Guid id)
            query = query.Where(m => m.Id != id);
        return query.AnyAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> GetActiveRobotIdsByModelAsync(Guid modelId, CancellationToken cancellationToken) =>
        await db.Robots.AsNoTracking()
            .Where(r => r.ModelId == modelId && r.ProvisioningState == RobotProvisioningStates.Active)
            .Select(r => r.Id)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(RobotModel model, CancellationToken cancellationToken) =>
        await db.RobotModels.AddAsync(model, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken) =>
        db.SaveChangesAsync(cancellationToken);
}
