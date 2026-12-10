using System.Text.Json;
using LiBot.Api.Controllers;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services.Robot;
using LiBot.Application.Workflow.BookGuidance;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class PatrolReportingTests
{
    [Fact]
    public async Task RecordPatrolEvidencePersistsFallenBookObjectPoseAndQrCode()
    {
        var dataService = new FakeWorkflowDataService();
        var storage = new FakePatrolEvidenceStorage();
        var controller = new WorkflowDataController(
            dataService,
            new StubBookGuidanceService(),
            new StubPatrolNotificationPublisher(),
            new StubInventoryWorkflowRepository(),
            storage,
            new ConfigurationBuilder().Build(),
            NullLogger<WorkflowDataController>.Instance);

        var evidenceId = Guid.NewGuid();
        var request = new PatrolEvidenceRequest
        {
            JobId = dataService.JobId,
            RuntimeId = "real",
            ExecutionId = "exec-1",
            PathId = "P1",
            EvidenceId = evidenceId,
            EvidenceType = "OBSERVATION",
            Category = "FALLEN_BOOK",
            Severity = "HIGH",
            ObjectLabel = "book",
            Confidence = 0.91,
            QrCode = "BOOK-00123",
            SensorSources = ["camera"],
            RobotPose = JsonSerializer.SerializeToElement(new { x = 3.42, y = 1.18, theta = 1.57 }),
            ObjectPose = JsonSerializer.SerializeToElement(new { x = 3.45, y = 1.95 }),
            ObservedAtUtc = DateTimeOffset.Parse("2026-12-10T10:04:12Z"),
            ImageBase64 = Convert.ToBase64String([0xff, 0xd8, 0xff, 0x00]),
            NotifyLibrarian = false
        };

        var result = Assert.IsType<OkObjectResult>(await controller.RecordPatrolEvidence(request, default));
        Assert.NotNull(result.Value);
        var saved = Assert.Single(dataService.Events, e => e.EventType == "PATROL_OBSERVATION");
        using var doc = JsonDocument.Parse(saved.Data!);
        Assert.Equal("FALLEN_BOOK", doc.RootElement.GetProperty("category").GetString());
        Assert.Equal("BOOK-00123", doc.RootElement.GetProperty("qr_code").GetString());
        Assert.Equal("OPEN", doc.RootElement.GetProperty("resolution_status").GetString());
        Assert.Equal(3.45, doc.RootElement.GetProperty("object_pose").GetProperty("x").GetDouble(), 2);
    }

    [Fact]
    public async Task GeneratePatrolReportProducesFourTierSchema()
    {
        var dataService = new FakeWorkflowDataService();
        var controller = new PatrolActionsController(
            dataService,
            new StubRobotRuntimeService(),
            new StubPatrolNotificationPublisher(),
            NullLogger<PatrolActionsController>.Instance);

        var ep1 = Guid.NewGuid();
        var ep2 = Guid.NewGuid();
        var jobEventId = Guid.NewGuid();

        // Seed an observation recorded earlier via RecordPatrolEvidence
        var evidenceId = Guid.NewGuid();
        dataService.Events.Add((dataService.JobId, "PATROL_OBSERVATION", JsonSerializer.Serialize(new
        {
            evidence_id = evidenceId,
            execution_id = "exec-patrol",
            path_id = "P1",
            endpoint_name = "Kệ A2",
            category = "FALLEN_BOOK",
            severity = "HIGH",
            object_label = "book",
            confidence = 0.91,
            qr_code = "BOOK-00123",
            sensor_sources = new[] { "camera" },
            robot_pose = new { x = 1.0, y = 1.0, theta = 0.0 },
            object_pose = new { x = 1.8, y = 1.1 },
            message = "Phát hiện sách rớt.",
            resolution_status = "OPEN",
            upload_status = "UPLOADED",
            object_key = "evidence/2026-12-10/test.jpg",
            observed_at = DateTime.UtcNow
        })));

        // Record path coverage with duration_sec and avoided_obstacles_count
        var coverageReq = new PatrolActionRequest(
            dataService.JobId,
            "real",
            "UPDATE_PATH_COVERAGE",
            JsonSerializer.SerializeToElement(new
            {
                execution_id = "exec-patrol",
                job_event_id = jobEventId,
                path_id = "P1",
                from_endpoint_id = ep1,
                from_endpoint_name = "Trạm sạc",
                to_endpoint_id = ep2,
                to_endpoint_name = "Đầu kệ A1",
                move_status = "COMPLETED",
                actual_distance_m = 8.4,
                duration_sec = 45.2,
                avoided_obstacles_count = 2,
                planned_path_count = 1
            }),
            "idem-cov-1");
        Assert.IsType<OkObjectResult>(await controller.Execute(coverageReq, default));

        var reportReq = new PatrolActionRequest(
            dataService.JobId,
            "real",
            "GENERATE_PATROL_REPORT",
            JsonSerializer.SerializeToElement(new
            {
                execution_id = "exec-patrol",
                map_id = dataService.MapId,
                target_endpoints = new[] { ep2 },
                battery_start_pct = 88.0,
                battery_end_pct = 82.5
            }),
            "idem-rep-1");
        Assert.IsType<OkObjectResult>(await controller.Execute(reportReq, default));

        Assert.NotNull(dataService.SavedPatrolReport);
        using var doc = JsonDocument.Parse(dataService.SavedPatrolReport!.Data);
        var root = doc.RootElement;
        Assert.Equal("2.0", root.GetProperty("schema_version").GetString());
        var summary = root.GetProperty("summary");
        Assert.Equal("Main Floor", summary.GetProperty("map_name").GetString());
        Assert.Equal(8.4, summary.GetProperty("total_distance_m").GetDouble(), 2);
        Assert.Equal(1, summary.GetProperty("anomaly_counts").GetProperty("fallen_books").GetInt32());
        Assert.Equal(2, summary.GetProperty("anomaly_counts").GetProperty("obstacles_avoided").GetInt32());
        Assert.Equal(1, root.GetProperty("paths").GetArrayLength());
        Assert.Equal(45.2, root.GetProperty("paths")[0].GetProperty("duration_sec").GetDouble(), 2);
        Assert.Equal(1, root.GetProperty("observations").GetArrayLength());
        Assert.Equal("BOOK-00123", root.GetProperty("observations")[0].GetProperty("qr_code").GetString());
        Assert.Equal(1, root.GetProperty("images").GetArrayLength());
        Assert.Equal(0, root.GetProperty("diagnostics").GetProperty("failed_uploads_count").GetInt32());
    }

    [Fact]
    public async Task ResolvePatrolObservationValidatesStatusAndReturnsExpectedHttpCodes()
    {
        var repo = new StubWorkflowReportsRepository();
        var controller = new WorkflowReportsController(repo);
        var reportId = Guid.NewGuid();
        var evidenceId = Guid.NewGuid();

        Assert.IsType<BadRequestObjectResult>(
            await controller.ResolvePatrolObservation(reportId, evidenceId, new ResolvePatrolObservationRequest("INVALID"), default));

        repo.ResolveOutcome = true;
        var ok = Assert.IsType<OkObjectResult>(
            await controller.ResolvePatrolObservation(reportId, evidenceId, new ResolvePatrolObservationRequest("resolved"), default));
        Assert.Equal("RESOLVED", repo.LastResolutionStatus);
        Assert.NotNull(ok.Value);
    }

    private sealed class FakeWorkflowDataService : IWorkflowDataService
    {
        public Guid JobId { get; } = Guid.NewGuid();
        public Guid MapId { get; } = Guid.NewGuid();
        public List<(Guid JobId, string EventType, string? Data)> Events { get; } = [];
        public PatrolReportWriteData? SavedPatrolReport { get; private set; }

        public Task<SimulationEndpointRecord?> GetSimulationEndpointAsync(CancellationToken cancellationToken) => Task.FromResult<SimulationEndpointRecord?>(null);
        public Task<SimulationMapRecord?> GetMapAsync(Guid mapId, CancellationToken cancellationToken) =>
            Task.FromResult<SimulationMapRecord?>(mapId == MapId ? new SimulationMapRecord(MapId, "Main Floor", 100, 100) : null);
        public Task<WorkflowJobRecord?> GetJobAsync(Guid jobId, CancellationToken cancellationToken) =>
            Task.FromResult<WorkflowJobRecord?>(jobId == JobId ? new WorkflowJobRecord("real", DateTime.UtcNow.AddMinutes(-5)) : null);
        public Task<PatrolMapRecord?> GetPatrolMapAsync(Guid mapId, CancellationToken cancellationToken) => Task.FromResult<PatrolMapRecord?>(null);
        public Task<IReadOnlyList<PatrolEndpointRecord>> GetPatrolEndpointsAsync(IReadOnlyCollection<Guid> endpointIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PatrolEndpointRecord>>([]);
        public Task<Guid?> ResolveShelfLevelAsync(string? shelfCode, int? levelNumber, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);
        public Task<InventoryBookRecord?> GetInventoryBookAsync(string barcode, CancellationToken cancellationToken) => Task.FromResult<InventoryBookRecord?>(null);
        public Task RecordInventoryAsync(string barcode, Guid? shelfLevelId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<Guid> AppendJobStepDataAsync(Guid jobId, string eventType, string? data, CancellationToken cancellationToken)
        {
            Events.Add((jobId, eventType, data));
            return Task.FromResult(Guid.NewGuid());
        }
        public Task<IReadOnlyList<string?>> GetJobEventDataAsync(Guid jobId, string eventType, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string?>>(Events.Where(e => e.JobId == jobId && e.EventType == eventType).Select(e => e.Data).ToArray());
        public Task<int> CountMissingBooksAsync(IReadOnlyCollection<Guid> shelfLevelIds, IReadOnlyCollection<string> scannedBarcodes, CancellationToken cancellationToken) => Task.FromResult(0);
        public Task<Guid> SaveInventoryReportAsync(Guid jobId, string scopeType, int totalBooksScanned, int correctlyPlaced, int misplaced, int missing, string data, CancellationToken cancellationToken) =>
            Task.FromResult(Guid.NewGuid());
        public Task<Guid> SavePatrolReportAsync(Guid jobId, PatrolReportWriteData report, CancellationToken cancellationToken)
        {
            SavedPatrolReport = report;
            return Task.FromResult(Guid.NewGuid());
        }
    }

    private sealed class FakePatrolEvidenceStorage : IPatrolEvidenceStorage
    {
        public bool IsConfigured => true;
        public Task UploadAsync(string objectKey, string contentType, byte[] data, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<long?> GetObjectSizeAsync(string objectKey, CancellationToken cancellationToken) => Task.FromResult<long?>(4);
        public string CreateReadUrl(string objectKey, TimeSpan lifetime) => $"https://example.test/{objectKey}";
        public string CreateUploadUrl(string objectKey, string contentType, TimeSpan lifetime) => $"https://example.test/upload/{objectKey}";
    }

    private sealed class StubWorkflowReportsRepository : IWorkflowReportsRepository
    {
        public bool? ResolveOutcome { get; set; }
        public string? LastResolutionStatus { get; private set; }
        public Task<ReportPage<InventoryReportListItem>> GetInventoryReportsAsync(int page, int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult(new ReportPage<InventoryReportListItem>([], 0, page, pageSize));
        public Task<InventoryReportDetailResponse?> GetInventoryReportAsync(Guid reportId, CancellationToken cancellationToken) =>
            Task.FromResult<InventoryReportDetailResponse?>(null);
        public Task<ReportPage<PatrolReportListItem>> GetPatrolReportsAsync(int page, int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult(new ReportPage<PatrolReportListItem>([], 0, page, pageSize));
        public Task<PatrolReportDetailResponse?> GetPatrolReportAsync(Guid reportId, CancellationToken cancellationToken) =>
            Task.FromResult<PatrolReportDetailResponse?>(null);
        public Task<bool?> ResolvePatrolObservationAsync(Guid reportId, Guid evidenceId, string resolutionStatus, CancellationToken cancellationToken)
        {
            LastResolutionStatus = resolutionStatus;
            return Task.FromResult(ResolveOutcome);
        }
    }

    private sealed class StubBookGuidanceService : IBookGuidanceService
    {
        public Task<BookGuidanceSearchResult> SearchAsync(string? query, string? genre, string matchMode, int page, int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult(new BookGuidanceSearchResult([], 0, page, pageSize));
        public Task<BookGuidanceBook?> GetBookAsync(Guid bookId, CancellationToken cancellationToken) =>
            Task.FromResult<BookGuidanceBook?>(null);
        public Task<BookGuidanceShelfGuide?> GetShelfGuideAsync(Guid shelfId, CancellationToken cancellationToken) =>
            Task.FromResult<BookGuidanceShelfGuide?>(null);
    }

    private sealed class StubPatrolNotificationPublisher : IPatrolNotificationPublisher
    {
        public Task PublishPatrolObservationAsync(PatrolObservationNotification notification, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PublishPatrolCompletedAsync(PatrolCompletedNotification notification, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class StubInventoryWorkflowRepository : IInventoryWorkflowRepository
    {
        public Task<IReadOnlyList<InventoryShelfScopeItem>> ResolveScopeAsync(string scopeType, IReadOnlyCollection<Guid> scopeIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InventoryShelfScopeItem>>([]);
        public Task<InventoryExpectedBookItem?> FindExpectedBookByQrAsync(Guid shelfLevelId, string qrCode, CancellationToken cancellationToken) =>
            Task.FromResult<InventoryExpectedBookItem?>(null);
        public Task<InventoryExpectedBookItem?> FindExpectedBookAnywhereAsync(string qrCode, CancellationToken cancellationToken) =>
            Task.FromResult<InventoryExpectedBookItem?>(null);
        public Task UpsertBookItemInventoryStatusAsync(Guid bookItemId, string status, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<InventoryExpectedBookItem>> GetExpectedBooksForShelfLevelsAsync(IReadOnlyCollection<Guid> shelfLevelIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InventoryExpectedBookItem>>([]);
        public Task<IReadOnlyList<InventoryShelfLevelTarget>> GetShelfLevelsAsync(Guid shelfId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InventoryShelfLevelTarget>>([]);
        public Task UpdateShelfLastScannedAsync(Guid shelfId, DateTime scannedAtUtc, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<InventorySavedReportResult> SaveReportAndDetailsAsync(Guid jobId, string scopeType, int totalShelves, int totalBooksScanned, int totalAvailable, int totalMisplaced, int totalMissing, string data, IReadOnlyCollection<InventoryReportDetailWriteItem> details, CancellationToken cancellationToken) =>
            Task.FromResult(new InventorySavedReportResult(Guid.NewGuid(), 0));
    }

    private sealed class StubRobotRuntimeService : IRobotRuntimeService
    {
        public Task<RobotRuntimeStatusResponse> GetStatusAsync(string runtimeId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
        public Task<RobotCommandAckResponse> SendCommandAsync(string runtimeId, string command, JsonElement? payload, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }
}
