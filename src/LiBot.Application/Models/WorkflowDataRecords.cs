namespace LiBot.Application.Models;

public sealed record WorkflowJobRecord(DateTime? StartedAtUtc);
public sealed record InventoryBookRecord(Guid? ExpectedShelfLevelId, string? ExpectedShelfCode);
public sealed record PatrolMapRecord(Guid Id, Guid? FloorId, string Status);
public sealed record PatrolEndpointRecord(Guid Id, Guid MapId, string Name, double X, double Y, double Theta, bool IsActive);
