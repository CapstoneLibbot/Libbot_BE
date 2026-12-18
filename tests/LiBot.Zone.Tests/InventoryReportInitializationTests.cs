using System.Text.Json;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Domain.Library;
using LiBot.Infrastructure.Persistence;
using LiBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public class InventoryReportInitializationTests
{
    [Theory]
    [InlineData("AVAILABLE", InventoryReportDetailResult.Available)]
    [InlineData("MISPLACED", InventoryReportDetailResult.Misplaced)]
    [InlineData("UNKNOWN", null)]
    public async Task ScanStoresOnlyRecognizedBookResults(string status, InventoryReportDetailResult? expected)
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new LiBotDbContext(options);
        var job = new Job("Inventory", null, Guid.NewGuid(), Guid.NewGuid());
        var report = new InventoryReport(job.Id, "{}", 1, 0, 0, 0, 0, "{}");
        db.Jobs.Add(job);
        db.JobSteps.Add(new JobStep(job.Id, Guid.NewGuid(), 1, "PROCESS_DATA", "{}"));
        db.InventoryReports.Add(report);
        await db.SaveChangesAsync();
        var level = Guid.NewGuid();
        var verified = new[] { new LiBot.Application.Models.VerifiedInventoryBookItem(
            status == "UNKNOWN" ? null : Guid.NewGuid(), "QR", level, level, status, status != "UNKNOWN", false, false) };
        await new InventoryWorkflowRepository(db).SaveShelfScanAsync(job.Id, "{}", verified, [], default);
        var detail = await db.InventoryReportDetails.SingleAsync();
        Assert.Equal(expected, detail.Result);
        Assert.Equal(level, detail.DetectedShelfLevelId);
    }

    [Theory]
    [InlineData(true, InventoryReportDetailStatus.Complete)]
    [InlineData(false, InventoryReportDetailStatus.Fail)]
    public async Task FinalizationMarksOnlyUnobservedDetails(bool succeeded, InventoryReportDetailStatus expected)
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new LiBotDbContext(options);
        var job = new Job("Inventory", null, Guid.NewGuid(), Guid.NewGuid());
        var report = new InventoryReport(job.Id, "{}", 1, 0, 0, 0, 0, "{}");
        var pending = new LiBot.Domain.Inventory.InventoryReportDetail(report.Id, Guid.NewGuid(), "PENDING", Guid.NewGuid(), null, InventoryReportDetailStatus.Process, null);
        var observed = new LiBot.Domain.Inventory.InventoryReportDetail(report.Id, Guid.NewGuid(), "SEEN", Guid.NewGuid(), Guid.NewGuid(), InventoryReportDetailStatus.Complete, InventoryReportDetailResult.Available);
        db.Jobs.Add(job); db.InventoryReports.Add(report); db.InventoryReportDetails.AddRange(pending, observed);
        await db.SaveChangesAsync();
        var repository = new InventoryWorkflowRepository(db);
        await repository.FinalizeDetailStatusesAsync(job.Id, succeeded, default);
        await repository.FinalizeDetailStatusesAsync(job.Id, succeeded, default);
        Assert.Equal(expected, pending.Status);
        Assert.Null(pending.DetectedShelfLevelId);
        if (succeeded)
        {
            Assert.Equal(InventoryReportDetailResult.Missing, pending.Result);
        }
        else Assert.Null(pending.Result);
        Assert.Equal(InventoryReportDetailStatus.Complete, observed.Status);
        Assert.NotNull(observed.DetectedShelfLevelId);
    }

    [Fact]
    public async Task StartInitializationSnapshotsExpectedBooksAndScanUpdatesTheSameDetail()
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new LiBotDbContext(options);
        var shelfId = Guid.NewGuid();
        var selected = new ShelfLevel(shelfId, 1);
        var other = new ShelfLevel(Guid.NewGuid(), 1);
        var expectedBook = new BookItem(Guid.NewGuid(), "QR-ONE", selected.Id, selected.Id);
        var excludedBook = new BookItem(Guid.NewGuid(), "QR-TWO", other.Id, other.Id);
        var job = new Job("Inventory", null, Guid.NewGuid(), Guid.NewGuid());
        db.Jobs.Add(job);
        db.JobSteps.Add(new JobStep(job.Id, Guid.NewGuid(), 1, "PROCESS_DATA", "{}"));
        db.ShelfLevels.AddRange(selected, other);
        db.BookItems.AddRange(expectedBook, excludedBook);
        await db.SaveChangesAsync();
        var repository = new InventoryWorkflowRepository(db);
        var shelves = JsonSerializer.SerializeToElement(new[] { new { shelf_id = shelfId } });
        Assert.Empty(await db.InventoryReports.ToListAsync());
        await repository.InitializeReportAsync(job.Id, shelves, default);
        await repository.InitializeReportAsync(job.Id, shelves, default);
        var report = await db.InventoryReports.SingleAsync();
        var detail = await db.InventoryReportDetails.SingleAsync();
        Assert.Equal(expectedBook.Id, detail.BookItemId);
        Assert.Equal(selected.Id, detail.ExpectedShelfLevelId);
        Assert.Equal("QR-ONE", detail.QrCode);
        Assert.Equal(InventoryReportDetailStatus.Process, detail.Status);
        Assert.Null(detail.DetectedShelfLevelId);
        Assert.Null(detail.Result);
        var actual = Guid.NewGuid();
        var scan = JsonSerializer.Serialize(new { idempotency_key = "scan", request_fingerprint = "fingerprint" });
        var verified = new[] { new LiBot.Application.Models.VerifiedInventoryBookItem(expectedBook.Id, "QR-ONE", selected.Id, actual, "MISPLACED", true, true, false) };
        var observations = new[] { new LiBot.Application.Models.InventoryQrScanItem("QR-ONE", 1, IsTilted: true) };
        await repository.SaveShelfScanAndUpdateAsync(job.Id, scan, verified, observations, [], default);
        var updated = await db.InventoryReportDetails.SingleAsync();
        Assert.Equal(detail.Id, updated.Id);
        Assert.Equal(report.Id, updated.ReportId);
        Assert.Equal(InventoryReportDetailStatus.Complete, updated.Status);
        Assert.Equal(actual, updated.DetectedShelfLevelId);
        Assert.Equal(InventoryReportDetailResult.Misplaced, updated.Result);
    }
}
