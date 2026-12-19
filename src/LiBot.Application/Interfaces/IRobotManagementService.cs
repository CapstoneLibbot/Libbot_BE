using LiBot.Application.Models;

namespace LiBot.Application.Interfaces;

public interface IRobotManagementService
{
    Task<IReadOnlyList<RobotSummaryResponse>> GetAllAsync(
        string? provisioningState,
        string? connectionState,
        CancellationToken cancellationToken,
        string? search = null,
        Guid? activeMapId = null,
        string? localizationState = null);

    Task<RobotSummaryResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<RobotOperationResult<RobotProvisioningResponse>> CreateAsync(
        CreateRobotRequest request,
        DeviceJsonEndpointOptions endpointOptions,
        CancellationToken cancellationToken);

    Task<RobotOperationResult<RobotSummaryResponse>> UpdateAsync(
        Guid id,
        UpdateRobotRequest request,
        CancellationToken cancellationToken);

    Task<RobotOperationResult<RobotProvisioningResponse>> ReissueCredentialsAsync(
        Guid id,
        DeviceJsonEndpointOptions endpointOptions,
        CancellationToken cancellationToken);

    Task<RobotOperationResult<RobotProvisioningResponse>> FactoryResetAsync(
        Guid id,
        DeviceJsonEndpointOptions endpointOptions,
        CancellationToken cancellationToken);

    Task<RobotOperationResult<RobotSummaryResponse>> DecommissionAsync(
        Guid id,
        CancellationToken cancellationToken);

    Task<RobotOperationResult<DeviceConfigResponse>> GetDeviceConfigAsync(
        Guid robotId,
        string? headerSecret,
        bool authenticatedByRobotJwt,
        CancellationToken cancellationToken);

    Task<bool> VerifyMqttCredentialsAsync(
        Guid robotId,
        string rawSecret,
        CancellationToken cancellationToken);
}
