using LiBot.Application.Models;

namespace LiBot.Application.Interfaces;

public interface IRobotModelService
{
    Task<IReadOnlyList<RobotModelResponse>> GetAllAsync(bool includeInactive, CancellationToken cancellationToken);
    Task<RobotModelResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<RobotOperationResult<RobotModelResponse>> CreateAsync(RobotModelUpsertRequest request, CancellationToken cancellationToken);
    Task<RobotOperationResult<RobotModelResponse>> UpdateAsync(Guid id, RobotModelUpsertRequest request, CancellationToken cancellationToken);
}
