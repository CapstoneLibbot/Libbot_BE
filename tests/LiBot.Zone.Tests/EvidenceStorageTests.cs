using System.Reflection;
using System.Text.Json;
using LiBot.Api.Controllers;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Workflow.BookGuidance;
using LiBot.Domain.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class EvidenceStorageTests
{
    [Fact]
    public void DateKeyUsesVietnamObservationDateAndStableIds()
    {
        var job = Guid.NewGuid();
        var id = Guid.NewGuid();
        var before = DateTimeOffset.Parse("2026-12-03T16:59:59Z");
        var after = DateTimeOffset.Parse("2026-12-03T17:00:00Z");
        Assert.Equal($"evidence/2026-12-03/{job:N}_{id:N}.jpg", EvidenceObjectKey.ForDate(job, id, before));
        Assert.Equal($"evidence/2026-12-04/{job:N}_{id:N}.jpg", EvidenceObjectKey.ForDate(job, id, after));
        Assert.Equal(EvidenceObjectKey.ForDate(job, id, after), EvidenceObjectKey.ForDate(job, id, after.ToOffset(TimeSpan.FromHours(7))));
    }

    [Fact]
    public async Task PatrolSupportsNewAndLegacyKeysAndDoesNotReuploadOnRetry()
    {
        var fixture = new Fixture();
        var job = fixture.Job;
        var id = Guid.NewGuid();
        var observed = DateTimeOffset.Parse("2026-12-03T17:00:00Z");
        var request = new PatrolEvidenceRequest { JobId = job, EvidenceId = id, ExecutionMode = "real",
            EvidenceType = "OBSERVATION", PathId = "p", Category = "OBSTACLE", ObservedAtUtc = observed,
            ImageBase64 = Convert.ToBase64String([0xff, 0xd8, 0xff, 0x00]), NotifyLibrarian = false };
        Assert.IsType<OkObjectResult>(await fixture.Controller.RecordPatrolEvidence(request, default));
        Assert.IsType<OkObjectResult>(await fixture.Controller.RecordPatrolEvidence(request, default));
        var report = Assert.Single(fixture.PatrolReportWrites);
        Assert.Equal(PatrolReportStatus.Process, report.Status);
        Assert.True(report.OnlyWhileProcessing);
        Assert.Single(fixture.Storage.Uploaded);
        Assert.Equal(EvidenceObjectKey.ForDate(job, id, observed), fixture.Storage.Uploaded[0]);
        Assert.IsType<OkObjectResult>(await fixture.Controller.GetPatrolEvidenceDownloadUrl(id, job, default));
        Assert.IsType<NotFoundObjectResult>(await fixture.Controller.GetPatrolEvidenceDownloadUrl(id, Guid.NewGuid(), default));

        var oldId = Guid.NewGuid();
        fixture.Events.Add((job, "PATROL_OBSERVATION", JsonSerializer.Serialize(new {
            evidence_id = oldId, object_key = EvidenceObjectKey.LegacyPatrol(job, oldId) })));
        Assert.IsType<OkObjectResult>(await fixture.Controller.GetPatrolEvidenceDownloadUrl(oldId, job, default));
        var invalidId = Guid.NewGuid();
        fixture.Events.Add((job, "PATROL_OBSERVATION", JsonSerializer.Serialize(new {
            evidence_id = invalidId, observed_at = observed, object_key = EvidenceObjectKey.ForDate(Guid.NewGuid(), invalidId, observed) })));
        Assert.IsType<NotFoundObjectResult>(await fixture.Controller.GetPatrolEvidenceDownloadUrl(invalidId, job, default));
    }

    [Fact]
    public async Task PresignedUploadSupportsDateAndLegacyRequests()
    {
        var fixture = new Fixture();
        var id = Guid.NewGuid();
        var observed = DateTimeOffset.Parse("2026-12-03T17:00:00Z");
        var request = new PatrolEvidenceUploadUrlRequest { JobId = fixture.Job, EvidenceId = id, ExecutionMode = "real", ObservedAtUtc = observed };
        var result = Assert.IsType<OkObjectResult>(await fixture.Controller.CreatePatrolEvidenceUploadUrl(request, default));
        Assert.Equal(EvidenceObjectKey.ForDate(fixture.Job, id, observed), Property(result.Value!, "objectKey"));
        request = new PatrolEvidenceUploadUrlRequest { JobId = fixture.Job, EvidenceId = id, ExecutionMode = "real" };
        result = Assert.IsType<OkObjectResult>(await fixture.Controller.CreatePatrolEvidenceUploadUrl(request, default));
        Assert.Equal(EvidenceObjectKey.LegacyPatrol(fixture.Job, id), Property(result.Value!, "objectKey"));
        var legacyKey = EvidenceObjectKey.LegacyPatrol(fixture.Job, id);
        fixture.Storage.Uploaded.Add(legacyKey);
        var record = new PatrolEvidenceRequest { JobId = fixture.Job, EvidenceId = id, ExecutionMode = "real",
            EvidenceType = "OBSERVATION", PathId = "p", Category = "OBSTACLE", ObservedAtUtc = observed,
            ObjectKey = legacyKey, NotifyLibrarian = false };
        Assert.IsType<OkObjectResult>(await fixture.Controller.RecordPatrolEvidence(record, default));
        Assert.IsType<OkObjectResult>(await fixture.Controller.GetPatrolEvidenceDownloadUrl(id, fixture.Job, default));

        var datedId = Guid.NewGuid();
        var datedKey = EvidenceObjectKey.ForDate(fixture.Job, datedId, observed);
        fixture.Storage.Uploaded.Add(datedKey);
        record = new PatrolEvidenceRequest { JobId = fixture.Job, EvidenceId = datedId, ExecutionMode = "real",
            EvidenceType = "OBSERVATION", PathId = "p", Category = "OBSTACLE", ObservedAtUtc = observed,
            ObjectKey = datedKey, NotifyLibrarian = false };
        Assert.IsType<OkObjectResult>(await fixture.Controller.RecordPatrolEvidence(record, default));
        Assert.IsType<OkObjectResult>(await fixture.Controller.GetPatrolEvidenceDownloadUrl(datedId, fixture.Job, default));

        var otherId = Guid.NewGuid();
        record = new PatrolEvidenceRequest { JobId = fixture.Job, EvidenceId = otherId, ExecutionMode = "real",
            EvidenceType = "OBSERVATION", PathId = "p", Category = "OBSTACLE", ObservedAtUtc = observed,
            ObjectKey = "evidence/2026-12-04/unrelated.jpg", NotifyLibrarian = false };
        Assert.IsType<BadRequestObjectResult>(await fixture.Controller.RecordPatrolEvidence(record, default));
    }

    [Fact]
    public async Task InventoryStoresKeysReturnsLegacyImagesAndRetriesFailures()
    {
        var fixture = new Fixture();
        var id = Guid.NewGuid();
        var time = DateTimeOffset.Parse("2026-12-03T17:00:00Z");
        var image = Convert.ToBase64String([0xff, 0xd8, 0xff, 0x00]);
        var request = new InventoryEvidenceRequest(fixture.Job, "real", fixture.Shelf, "A", id, 0.8, 30, time, image);
        fixture.Storage.Fail = true;
        Assert.Equal(503, Assert.IsType<ObjectResult>(await fixture.Controller.RecordInventoryEvidence(request, default)).StatusCode);
        Assert.Empty(fixture.Events);
        fixture.Storage.Fail = false;
        Assert.IsType<OkObjectResult>(await fixture.Controller.RecordInventoryEvidence(request, default));
        Assert.IsType<OkObjectResult>(await fixture.Controller.RecordInventoryEvidence(request, default));
        Assert.Single(fixture.Storage.Uploaded);
        var stored = Assert.Single(fixture.Events).Data;
        using var document = JsonDocument.Parse(stored!);
        Assert.Equal(EvidenceObjectKey.ForDate(fixture.Job, id, time), document.RootElement.GetProperty("object_key").GetString());
        Assert.False(document.RootElement.TryGetProperty("image_base64", out _));
        Assert.IsType<OkObjectResult>(await fixture.Controller.GetInventoryEvidenceDownloadUrl(id, fixture.Job, default));
        var oldId = Guid.NewGuid();
        fixture.Events.Add((fixture.Job, "INVENTORY_TILT_OBSERVATION", JsonSerializer.Serialize(new { observation_id = oldId, image_base64 = image })));
        var legacy = Assert.IsType<OkObjectResult>(await fixture.Controller.GetInventoryEvidenceDownloadUrl(oldId, fixture.Job, default));
        Assert.Equal(image, Property(legacy.Value!, "imageBase64"));
        Assert.IsType<NotFoundObjectResult>(await fixture.Controller.GetInventoryEvidenceDownloadUrl(oldId, Guid.NewGuid(), default));
        var invalidId = Guid.NewGuid();
        fixture.Events.Add((fixture.Job, "INVENTORY_TILT_OBSERVATION", JsonSerializer.Serialize(new {
            observation_id = invalidId, observed_at_utc = time, object_key = EvidenceObjectKey.ForDate(Guid.NewGuid(), invalidId, time) })));
        Assert.IsType<NotFoundObjectResult>(await fixture.Controller.GetInventoryEvidenceDownloadUrl(invalidId, fixture.Job, default));
    }

    [Fact]
    public async Task InventoryRetryAfterDatabaseFailureReusesObjectKey()
    {
        var fixture = new Fixture { FailAppend = true };
        var id = Guid.NewGuid();
        var request = new InventoryEvidenceRequest(fixture.Job, "real", fixture.Shelf, "A", id, 0.8, 30,
            DateTimeOffset.Parse("2026-12-03T17:00:00Z"), Convert.ToBase64String([0xff, 0xd8, 0xff]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Controller.RecordInventoryEvidence(request, default));
        Assert.Empty(fixture.Events);
        fixture.FailAppend = false;
        Assert.IsType<OkObjectResult>(await fixture.Controller.RecordInventoryEvidence(request, default));
        Assert.Equal(2, fixture.Storage.Uploaded.Count);
        Assert.Equal(fixture.Storage.Uploaded[0], fixture.Storage.Uploaded[1]);
        Assert.Single(fixture.Events);
    }

    private static object? Property(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);

    private sealed class Fixture
    {
        public Guid Job { get; } = Guid.NewGuid();
        public Guid Shelf { get; } = Guid.NewGuid();
        public List<(Guid Job, string Type, string? Data)> Events { get; } = [];
        public List<PatrolReportWriteData> PatrolReportWrites { get; } = [];
        public FakeStorage Storage { get; } = new();
        public bool FailAppend { get; set; }
        public WorkflowDataController Controller { get; }

        public Fixture()
        {
            var data = Proxy<IWorkflowDataService>.Make((name, args) => name switch
            {
                "GetJobAsync" => Task.FromResult<WorkflowJobRecord?>((Guid)args[0]! == Job ? new("real", null) : null),
                "GetJobEventDataAsync" => Task.FromResult<IReadOnlyList<string?>>(Events.Where(e => e.Job == (Guid)args[0]! && e.Type == (string)args[1]!).Select(e => e.Data).ToArray()),
                "AppendJobStepDataAsync" => Append((Guid)args[0]!, (string)args[1]!, (string?)args[2]),
                "SavePatrolReportAsync" => SavePatrolReport((PatrolReportWriteData)args[1]!),
                _ => throw new NotImplementedException(name)
            });
            var endpoint = new InventoryNavigationTargetRecord(Guid.NewGuid(), "A", 0, 0, 0, Guid.NewGuid());
            var shelf = new InventoryShelfScopeRecord(Shelf, "A", "A", endpoint, [], endpoint, endpoint);
            var inventory = Proxy<IInventoryWorkflowRepository>.Make((name, _) => name == "GetShelfScopeAsync"
                ? Task.FromResult<InventoryShelfScopeRecord?>(shelf) : throw new NotImplementedException(name));
            Controller = new WorkflowDataController(data, Proxy<IBookGuidanceService>.Make((name, _) => throw new NotImplementedException(name)),
                Proxy<IPatrolNotificationPublisher>.Make((_, _) => Task.CompletedTask), inventory, Storage,
                new ConfigurationBuilder().Build(), NullLogger<WorkflowDataController>.Instance)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
        }

        private Task<Guid> SavePatrolReport(PatrolReportWriteData report)
        {
            PatrolReportWrites.Add(report);
            return Task.FromResult(Guid.NewGuid());
        }

        private Task<Guid> Append(Guid job, string type, string? data)
        {
            if (FailAppend) throw new InvalidOperationException("Database unavailable");
            Events.Add((job, type, data));
            return Task.FromResult(Guid.NewGuid());
        }
    }

    public class Proxy<T> : DispatchProxy where T : class
    {
        public Func<string, object?[], object?> Handler { get; set; } = null!;
        public static T Make(Func<string, object?[], object?> handler)
        {
            var result = Create<T, Proxy<T>>();
            ((Proxy<T>)(object)result).Handler = handler;
            return result;
        }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!.Name, args ?? []);
    }

    private sealed class FakeStorage : IPatrolEvidenceStorage
    {
        public bool IsConfigured => true;
        public bool Fail { get; set; }
        public List<string> Uploaded { get; } = [];
        public string CreateUploadUrl(string objectKey, string contentType, TimeSpan lifetime) => objectKey;
        public string CreateDownloadUrl(string objectKey, TimeSpan lifetime) => objectKey;
        public Task<bool> ExistsAsync(string objectKey, CancellationToken cancellationToken) => Task.FromResult(Uploaded.Contains(objectKey));
        public Task<long?> GetObjectSizeAsync(string objectKey, CancellationToken cancellationToken) => Task.FromResult<long?>(Uploaded.Contains(objectKey) ? 4 : null);
        public Task UploadAsync(string objectKey, string contentType, byte[] bytes, CancellationToken cancellationToken)
        {
            if (Fail) throw new IOException("Storage unavailable");
            Uploaded.Add(objectKey);
            return Task.CompletedTask;
        }
    }
}
