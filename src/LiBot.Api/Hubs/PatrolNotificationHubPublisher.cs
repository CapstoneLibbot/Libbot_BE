using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using Microsoft.AspNetCore.SignalR;

namespace LiBot.Api.Hubs;

public sealed class PatrolNotificationHubPublisher(IHubContext<RobotHub> hub) : IPatrolNotificationPublisher
{
    public async Task PublishPatrolCompletedAsync(PatrolCompletedNotification notification, CancellationToken cancellationToken)
    {
        var method = string.Equals(notification.Status, "FAILED", StringComparison.OrdinalIgnoreCase)
            ? "PATROL_FAILED"
            : "PATROL_COMPLETED";
        var message = notification.Status switch
        {
            "PARTIAL" => "Lượt tuần tra đã kết thúc nhưng có endpoint bị bỏ qua hoặc ảnh chưa lưu được.",
            "FAILED" => "Lượt tuần tra không thể hoàn tất. Hãy kiểm tra báo cáo và trạng thái robot.",
            _ => "Lượt tuần tra thư viện đã hoàn tất."
        };
        var clients = hub.Clients.Group(RobotHub.LibrarianGroup);
        await clients.SendAsync(method, notification, cancellationToken);
        await clients.SendAsync("LibrarianNotification", new
        {
            type = notification.Status == "PARTIAL" ? "PATROL_PARTIAL" : method,
            jobId = notification.JobId,
            reportId = notification.ReportId,
            runtimeId = notification.RuntimeId,
            status = notification.Status,
            message,
            plannedEndpointCount = notification.PlannedEndpointCount,
            visitedEndpointCount = notification.VisitedEndpointCount,
            skippedEndpointCount = notification.SkippedEndpointCount,
            endpointCaptureCount = notification.EndpointCaptureCount,
            captureFailureCount = notification.CaptureFailureCount,
            coveragePercent = notification.CoveragePercent,
            completedAtUtc = notification.CompletedAtUtc
        }, cancellationToken);
    }

    public Task PublishPatrolObservationAsync(PatrolObservationNotification notification, CancellationToken cancellationToken) =>
        hub.Clients.Group(RobotHub.LibrarianGroup)
            .SendAsync("LibrarianNotification", new
            {
                type = "PATROL_OBSERVATION_DETECTED",
                jobId = notification.JobId,
                evidenceId = notification.EvidenceId,
                runtimeId = notification.RuntimeId,
                category = notification.Category,
                severity = notification.Severity,
                message = notification.Message,
                executionId = notification.ExecutionId,
                pathId = notification.PathId,
                endpointId = notification.EndpointId,
                endpointName = notification.EndpointName,
                observedAtUtc = notification.ObservedAtUtc
            }, cancellationToken);
}
