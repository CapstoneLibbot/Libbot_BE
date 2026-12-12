using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record PatrolCompletedNotification(
    Guid JobId,
    Guid ReportId,
    string ReportType,
    [property: JsonPropertyName("execution_mode")] string ExecutionMode,
    int ObservationCount,
    int FallenBookCount,
    int UnknownObstacleCount,
    int OtherWarningCount,
    DateTime CompletedAtUtc,
    string Status = "COMPLETED",
    int PlannedEndpointCount = 0,
    int VisitedEndpointCount = 0,
    int SkippedEndpointCount = 0,
    int EndpointCaptureCount = 0,
    int CaptureFailureCount = 0,
    int CoveredPathCount = 0,
    int TotalPathCount = 0,
    double CoveragePercent = 0);
