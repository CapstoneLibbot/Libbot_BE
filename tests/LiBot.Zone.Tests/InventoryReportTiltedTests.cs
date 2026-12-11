using LiBot.Domain.Job;
using LiBot.Domain.Enums;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public class InventoryReportTiltedTests
{
    [Theory]
    [InlineData("{\"totalLeaningBookDetections\":3}", 3)]
    [InlineData("{\"totalLeaningBookDetections\":-1}", 0)]
    [InlineData("{\"totalLeaningBookDetections\":\"3\"}", 0)]
    [InlineData("not json", 0)]
    public void CapturesTiltedCountFromReportData(string data, int expected)
    {
        var report = new InventoryReport(Guid.NewGuid(), "SHELVES", 1, 0, 0, 0, 0, data);
        Assert.Equal(expected, report.TotalTilted);
    }

    [Theory]
    [InlineData("{\"scopeComplete\":true}", InventoryReportStatus.Complete)]
    [InlineData("{\"scopeComplete\":false}", InventoryReportStatus.PartiallyCompleted)]
    public void CapturesScopeCompletionStatus(string data, InventoryReportStatus expected)
    {
        var report = new InventoryReport(Guid.NewGuid(), "{}", 1, 0, 0, 0, 0, data);
        report.UpdateJobStatus("Completed");
        Assert.Equal(expected, report.Status);
    }

    [Theory]
    [InlineData("Pending", InventoryReportStatus.Process)]
    [InlineData("Running", InventoryReportStatus.Process)]
    [InlineData("Failed", InventoryReportStatus.PartiallyCompleted)]
    [InlineData("Cancelled", InventoryReportStatus.PartiallyCompleted)]
    public void TracksJobLifecycle(string status, InventoryReportStatus expected)
    {
        var report = new InventoryReport(Guid.NewGuid(), "{}", 1, 0, 0, 0, 0, "{}");
        report.UpdateJobStatus(status);
        Assert.Equal(expected, report.Status);
    }
}
