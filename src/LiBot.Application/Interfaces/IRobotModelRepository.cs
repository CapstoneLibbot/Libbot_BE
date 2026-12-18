using LiBot.Domain.Robot;

namespace LiBot.Application.Interfaces;

public interface IRobotModelRepository
{
    Task<IReadOnlyList<RobotModel>> GetAllAsync(bool includeInactive, CancellationToken cancellationToken);
    Task<RobotModel?> GetByIdAsync(Guid id, bool tracking, CancellationToken cancellationToken);
    Task<bool> ExistsByCodeAsync(string normalizedCode, Guid? excludeId, CancellationToken cancellationToken);
    Task<IReadOnlyList<Guid>> GetActiveRobotIdsByModelAsync(Guid modelId, CancellationToken cancellationToken);
    Task AddAsync(RobotModel model, CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
