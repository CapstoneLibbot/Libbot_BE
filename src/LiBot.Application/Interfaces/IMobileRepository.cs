using LiBot.Application.Models;
using LiBot.Domain.Library;
using LiBot.Domain.Robot;

namespace LiBot.Application.Interfaces;

public interface IMobileRepository
{
    Task<bool> RobotExistsAsync(Guid robotId, CancellationToken cancellationToken);
    Task<MobileRobotBrief?> GetRobotBriefAsync(Guid robotId, CancellationToken cancellationToken);
    Task<string?> GetRobotNameAsync(Guid robotId, CancellationToken cancellationToken);
    Task<MobilePairedDeviceInfo?> GetLatestPairedDeviceAsync(Guid robotId, CancellationToken cancellationToken);
    Task<MobileDevice?> GetLatestPendingPairingAsync(Guid robotId, CancellationToken cancellationToken);
    Task AddMobileDeviceAsync(MobileDevice device, CancellationToken cancellationToken);
    Task<IReadOnlyList<MobileDevice>> GetActiveMobileDevicesForRobotAsync(Guid robotId, CancellationToken cancellationToken);
    Task<IReadOnlyList<MobileDevice>> GetValidPendingPairingsAsync(DateTime nowUtc, CancellationToken cancellationToken);
    Task<IReadOnlyList<MobileDevice>> GetOtherActiveDevicesAsync(Guid robotId, Guid excludeDeviceId, CancellationToken cancellationToken);
    Task<MobileDevice?> GetMobileDeviceByIdAsync(Guid deviceId, CancellationToken cancellationToken);
    Task<bool> IsMobileDeviceActiveAsync(Guid deviceId, Guid robotId, CancellationToken cancellationToken);
    Task<MobileMapFloorInfo?> GetMapFloorInfoAsync(Guid mapId, CancellationToken cancellationToken);
    Task<Guid?> GetMapFloorIdAsync(Guid mapId, CancellationToken cancellationToken);
    Task<IReadOnlyList<Endpoint>> GetActiveEndpointsOnMapAsync(Guid mapId, CancellationToken cancellationToken);
    Task<IReadOnlyList<Zone>> GetActiveZonesOnMapAsync(Guid mapId, CancellationToken cancellationToken);
    Task<MobileGuidanceWorkflowIds> GetGuidanceWorkflowIdsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<MobileBookCandidate>> GetBookCandidatesAsync(
        Guid? categoryId,
        string? categoryName,
        Guid? readyMapId,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<MobileBookLocation>> GetAvailableBookLocationsAsync(
        IReadOnlyList<Guid> bookIds,
        CancellationToken cancellationToken);
    Task<(IReadOnlyList<MobileFacilityItem> Items, int TotalCount)> SearchFacilitiesAsync(
        Guid? targetFloorId,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
