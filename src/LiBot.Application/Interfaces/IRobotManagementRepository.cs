using LiBot.Application.Models;
using LiBot.Domain.Robot;

namespace LiBot.Application.Interfaces;

public interface IRobotManagementRepository
{
    Task<IReadOnlyList<(Robot Robot, RobotModel Model)>> GetAllWithModelsAsync(
        string? provisioningState,
        CancellationToken cancellationToken);

    Task<(Robot Robot, RobotModel Model)?> GetWithModelAsync(
        Guid robotId,
        CancellationToken cancellationToken);

    Task<Robot?> GetRobotForUpdateAsync(Guid robotId, CancellationToken cancellationToken);
    Task<RobotModel?> GetActiveModelAsync(Guid modelId, CancellationToken cancellationToken);
    Task<RobotModel?> GetModelByIdAsync(Guid modelId, CancellationToken cancellationToken);
    Task<bool> ExistsBySerialAsync(string normalizedSerial, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetSerialNumbersByPrefixAsync(string prefix, CancellationToken cancellationToken);
    Task<IReadOnlyList<RobotCredential>> GetActiveCredentialsAsync(
        Guid robotId,
        bool tracking,
        CancellationToken cancellationToken);
    Task<DeviceMapConfig?> GetDesiredMapConfigAsync(Guid mapId, CancellationToken cancellationToken);
    Task AddRobotAsync(Robot robot, CancellationToken cancellationToken);
    Task AddCredentialAsync(RobotCredential credential, CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
    Task<Robot?> GetRobotByIdAsync(Guid robotId, bool tracking, CancellationToken cancellationToken);
    Task<bool> HasRunningJobAsync(Guid robotId, CancellationToken cancellationToken);
}
