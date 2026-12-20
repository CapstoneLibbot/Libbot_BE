namespace LiBot.Application.Models;

public sealed record MobilePairedDeviceInfo(
    Guid Id,
    string? DeviceName,
    DateTime? PairedAtUtc);

public sealed record MobileRobotBrief(
    Guid Id,
    string Name,
    string ProvisioningState,
    string ConnectionState,
    string LocalizationState,
    Guid? ReportedActiveMapId,
    Guid? DesiredActiveMapId);

public sealed record MobileMapFloorInfo(
    string Name,
    Guid FloorId,
    string FloorName);

public sealed record MobileGuidanceWorkflowIds(
    Guid? BookGuidanceWorkflowId,
    Guid? FacilityGuidanceWorkflowId);

public sealed record MobileBookCandidate(
    Guid Id,
    string Isbn,
    string Title,
    string? Author,
    string? CategoryName,
    string? Image);

public sealed record MobileBookLocation(
    Guid BookId,
    Guid? FloorId,
    string? FloorName,
    string? ShelfName,
    int? LevelNumber,
    Guid? EndpointId,
    Guid? EndpointMapId);

public sealed record MobileFacilityItem(
    Guid EndpointId,
    string Name,
    Guid FloorId,
    string FloorName,
    Guid MapId);
