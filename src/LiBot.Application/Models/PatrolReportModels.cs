namespace LiBot.Application.Models;

public sealed record PatrolReportItemDto(
    Guid Id,
    int Sequence,
    Guid EndpointId,
    string EndpointName,
    string Status,
    string? FailureReason,
    string? ObjectKey,
    string? ImageUrl,
    DateTime? CapturedAtUtc);

public sealed record PatrolReportDetailDto(
    Guid ReportId,
    Guid JobId,
    string JobName,
    Guid RobotId,
    string? RobotName,
    Guid? MapId,
    string? MapName,
    string Status,
    int TotalEndpoints,
    int CapturedCount,
    int FailedCount,
    DateTime? StartedAtUtc,
    DateTime? CompletedAtUtc,
    double? DurationSec,
    IReadOnlyList<PatrolReportItemDto> Items);
