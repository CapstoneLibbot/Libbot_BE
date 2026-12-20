namespace LiBot.Application.Models;

public sealed record MapShelfChecklistItem(
    Guid ShelfId,
    string ShelfName,
    string AisleName,
    bool Anchored);

public sealed record MapReadinessSummary(
    int ChargerCount,
    int ParkCount,
    int AssignedRobotsCount,
    IReadOnlyList<MapShelfChecklistItem> Shelves);

public sealed record MapShelfAnchorDetail(
    Guid Id,
    Guid ShelfId,
    Guid MapId,
    Guid StartEndpointId,
    Guid EndEndpointId,
    string ShelfName,
    string AisleName,
    string StartEndpointName,
    string EndEndpointName);

public sealed record MapRobotSnapshotItem(
    Guid Id,
    string Name,
    string SerialNumber,
    string ProvisioningState,
    string ConnectionState,
    string LocalizationState,
    Guid? DesiredActiveMapId,
    Guid? ReportedActiveMapId);
