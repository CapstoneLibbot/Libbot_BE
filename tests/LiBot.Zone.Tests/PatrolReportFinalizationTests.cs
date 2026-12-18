using System.Text.Json;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Infrastructure.Persistence;
using LiBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;
using LiBot.Api.Controllers;
using LiBot.Api.Hubs;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services.Robot;
using LiBot.Application.Services.Workflow;
using LiBot.Domain.Workflow;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Moq;

namespace LiBot.Tests.ZonePolicy;

public sealed class PatrolReportFinalizationTests
{
    [Fact]
    public async Task RobotUnavailableAtPreflightMarksPatrolReportFailed()
    {
        var job = new Job("patrol", null, Guid.NewGuid(), Guid.NewGuid());
        var task = new JobTask(job.Id, Guid.NewGuid(), 1, "patrol", "real");
        var config = JsonSerializer.SerializeToElement(new { sequence = "1", type = "END", @params = new { } });
        var document = new RobotWorkflowDocument(1, job.WorkflowId, "patrol", SystemWorkflowCodes.LibraryPatrol, "real",
            [new RobotWorkflowTaskDocument(Guid.NewGuid(), 1, "patrol", null,
                [new RobotWorkflowStepDocument(Guid.NewGuid(), 1, "END", config)])]);
        var data = new Mock<IJobDataService>();
        data.Setup(x => x.GetJobAsync(job.Id, true, It.IsAny<CancellationToken>())).ReturnsAsync(job);
        data.Setup(x => x.GetTaskAsync(job.Id, true, It.IsAny<CancellationToken>())).ReturnsAsync(task);
        data.Setup(x => x.GetRobotWorkflowDocumentAsync(job.Id, It.IsAny<CancellationToken>())).ReturnsAsync(document);
        var runtime = new Mock<IRobotRuntimeService>();
        runtime.Setup(x => x.Get("real")).Returns(new RobotRuntimeResponse("real", "real", "real", true, false, true, false, false, null, null, null));
        runtime.Setup(x => x.ValidateGuidanceStart("real", null)).Returns("Robot is unavailable.");
        var reports = new List<PatrolReportStatus>();
        var workflowData = new Mock<IWorkflowDataService>();
        workflowData.Setup(x => x.SavePatrolReportAsync(job.Id, It.IsAny<PatrolReportWriteData>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, PatrolReportWriteData report, CancellationToken _) => { reports.Add(report.Status); return Guid.NewGuid(); });
        var controller = new JobController(data.Object, Mock.Of<IWorkflowDocumentService>(), Mock.Of<IRobotCommandClient>(),
            runtime.Object, Mock.Of<IBookGuidanceRepository>(), Mock.Of<IFacilityGuidanceRepository>(),
            Mock.Of<IHubContext<RobotHub>>(), Mock.Of<ILogger<JobController>>(), workflowData: workflowData.Object)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        var response = await controller.Start(job.Id, new JobStartRequest(ExecutionMode: "real"), default);
        Assert.IsType<ConflictObjectResult>(response);
        Assert.Equal(new[] { PatrolReportStatus.Process, PatrolReportStatus.Fail }, reports);
    }

    [Theory]
    [InlineData("Completed", 2, PatrolReportStatus.Complete, "Complete")]
    [InlineData("Completed", 1, PatrolReportStatus.PartiallyCompleted, "PartiallyCompleted")]
    [InlineData("Completed", 0, PatrolReportStatus.Fail, "Fail")]
    [InlineData("Failed", 0, PatrolReportStatus.Fail, "Fail")]
    [InlineData("Failed", 1, PatrolReportStatus.PartiallyCompleted, "PartiallyCompleted")]
    [InlineData("Cancelled", 1, PatrolReportStatus.PartiallyCompleted, "PartiallyCompleted")]
    [InlineData("Failed", 2, PatrolReportStatus.PartiallyCompleted, "PartiallyCompleted")]
    public async Task FinalStatusUsesOutcomeAndImagesAcrossScope(string jobStatus, int capturedCount,
        PatrolReportStatus expected, string expectedText)
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new LiBotDbContext(options);
        var endpoints = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var job = new Job("patrol", null, Guid.NewGuid(), Guid.NewGuid());
        job.SetExecutionParameters("real", JsonSerializer.Serialize(new { target_endpoints = endpoints }));
        var step = new JobStep(job.Id, Guid.NewGuid(), 1, "CAPTURE_IMAGE", "{}");
        var report = new PatrolReport(job.Id, PatrolReportStatus.Process, "{\"images\":[{\"object_key\":\"preserved\"}]}");
        db.Jobs.Add(job);
        db.JobSteps.Add(step);
        db.PatrolReports.Add(report);
        foreach (var endpoint in endpoints.Take(capturedCount))
            db.JobEvents.Add(new JobEvent(step.Id, "PATROL_ENDPOINT_CAPTURE", JsonSerializer.Serialize(new
            { endpoint_id = endpoint, upload_status = "UPLOADED", object_key = "image.jpg" })));
        // Failed uploads do not count as photos.
        db.JobEvents.Add(new JobEvent(step.Id, "PATROL_ENDPOINT_CAPTURE", "{\"upload_status\":\"FAILED\",\"object_key\":null}"));
        await db.SaveChangesAsync();

        await new JobDataRepository(db).SetJobTaskStatusesAsync(job.Id, jobStatus, default);
        Assert.Equal(expected, report.Status);
        using var data = JsonDocument.Parse(report.Data!);
        Assert.Equal(expectedText, data.RootElement.GetProperty("status").GetString());
        Assert.Equal("preserved", data.RootElement.GetProperty("images")[0].GetProperty("object_key").GetString());
    }

    [Fact]
    public async Task ObstaclePhotoCountsAsProgressButNotAsEndpointCompletion()
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new LiBotDbContext(options);
        var job = new Job("patrol", null, Guid.NewGuid(), Guid.NewGuid());
        job.SetExecutionParameters("real", JsonSerializer.Serialize(new { target_endpoints = new[] { Guid.NewGuid() } }));
        var step = new JobStep(job.Id, Guid.NewGuid(), 1, "MOVE", "{}");
        var report = new PatrolReport(job.Id, PatrolReportStatus.Process, "{}");
        db.Jobs.Add(job); db.JobSteps.Add(step); db.PatrolReports.Add(report);
        db.JobEvents.Add(new JobEvent(step.Id, "PATROL_OBSERVATION", "{\"upload_status\":\"UPLOADED\",\"object_key\":\"obstacle.jpg\"}"));
        await db.SaveChangesAsync();
        await new JobDataRepository(db).SetJobTaskStatusesAsync(job.Id, "Failed", default);
        Assert.Equal(PatrolReportStatus.PartiallyCompleted, report.Status);
    }

    [Fact]
    public async Task DuplicateImagesCannotCompleteAnotherEndpoint()
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new LiBotDbContext(options);
        var first = Guid.NewGuid();
        var job = new Job("patrol", null, Guid.NewGuid(), Guid.NewGuid());
        job.SetExecutionParameters("real", JsonSerializer.Serialize(new { target_endpoints = new[] { new { endpoint_id = first }, new { endpoint_id = Guid.NewGuid() } } }));
        var step = new JobStep(job.Id, Guid.NewGuid(), 1, "CAPTURE_IMAGE", "{}");
        var report = new PatrolReport(job.Id, PatrolReportStatus.Process, "{}");
        db.Jobs.Add(job); db.JobSteps.Add(step); db.PatrolReports.Add(report);
        var image = JsonSerializer.Serialize(new { endpoint_id = first, upload_status = "UPLOADED", object_key = "image.jpg" });
        db.JobEvents.AddRange(new JobEvent(step.Id, "PATROL_ENDPOINT_CAPTURE", image), new JobEvent(step.Id, "PATROL_ENDPOINT_CAPTURE", image));
        await db.SaveChangesAsync();
        await new JobDataRepository(db).SetJobTaskStatusesAsync(job.Id, "Completed", default);
        Assert.Equal(PatrolReportStatus.PartiallyCompleted, report.Status);
    }
}
