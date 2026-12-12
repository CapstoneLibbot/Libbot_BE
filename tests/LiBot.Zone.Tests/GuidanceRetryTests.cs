using System.Text.Json;
using LiBot.Api.Controllers;
using LiBot.Api.Hubs;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services.Robot;
using LiBot.Application.Services.Workflow;
using LiBot.Domain.Job;
using LiBot.Domain.Workflow;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class GuidanceRetryTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task RetryingCreatesNewJobAndSendsFourFieldRequest(bool cancelled, bool missingEndpoint, bool simulation)
    {
        var workflow = new WorkflowDefinition("Facility guidance", null);
        workflow.SetCode("SEARCH_AND_GUIDE_TO_FACILITY");
        workflow.SetActive(true);
        var facilityId = Guid.NewGuid();
        var original = new Job("Guidance", null, Guid.NewGuid(), workflow.Id);
        var execution_mode = simulation ? "sim" : "real";
        original.SetExecutionParameters(execution_mode, JsonSerializer.Serialize(missingEndpoint ? new { target = (object?)null } : new { target = (object?)new { x = 1.5, y = 2, theta = 0 } }));
        if (simulation)
        {
            var store = typeof(JobController).Assembly.GetType("LiBot.Api.Controllers.SimulationExecutionStore")!;
            store.GetMethod("TryStart")!.Invoke(null, [original.Id, execution_mode, new { status = "ACCEPTED" }, false]);
            store.GetMethod("TryUpdate")!.Invoke(null, [original.Id, new { status = "FAILED" }, false]);
        }
        else if (cancelled) original.Cancel(); else original.Fail();
        Job? created = null;
        RobotWorkflowDocument? savedDocument = null;
        var data = new Mock<IJobDataService>();
        data.Setup(x => x.GetJobAsync(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, bool _, CancellationToken _) => id == original.Id ? original : id == created?.Id ? created : null);
        data.Setup(x => x.GetWorkflowAsync(workflow.Id, It.IsAny<bool>(), It.IsAny<CancellationToken>())).ReturnsAsync(workflow);
        data.Setup(x => x.RobotExistsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        data.Setup(x => x.MapExistsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        data.Setup(x => x.GetRobotNameAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync("Robot");
        data.Setup(x => x.CreateJobAsync(It.IsAny<Job>(), It.IsAny<RobotWorkflowDocument>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((Job job, RobotWorkflowDocument document, string runtime, string? context, CancellationToken _) =>
            { created = job; savedDocument = document; job.SetExecutionParameters(runtime, context); return Task.CompletedTask; });
        data.Setup(x => x.GetRobotWorkflowDocumentAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => savedDocument);
        data.Setup(x => x.GetInitialContextAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => created?.ScopeContext);
        data.Setup(x => x.GetTaskAsync(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, bool _, CancellationToken _) => created is null ? null : new JobTask(id, workflow.Id, 1, "Guidance", created.ExecutionMode));
        data.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var runtime = new Mock<IRobotRuntimeService>();
        runtime.Setup(x => x.Get(execution_mode)).Returns(new RobotRuntimeResponse(execution_mode, execution_mode, execution_mode, true, false, true, false, false, null, null, null));
        var sourceSteps = new[] { "MOVE", "NOTIFY", "END", "END" }.Select((type, index) =>
            new RobotWorkflowTaskDocument(Guid.NewGuid(), index + 1, type, null,
                [new RobotWorkflowStepDocument(Guid.NewGuid(), index + 1, type, JsonSerializer.SerializeToElement(new { id = index.ToString() }))])).ToArray();
        var source = new RobotWorkflowDocument(1, workflow.Id, workflow.Name, workflow.Code!, execution_mode, sourceSteps);
        data.Setup(x => x.GetWorkflowStepsAsync(workflow.Id, It.IsAny<CancellationToken>())).ReturnsAsync(
            sourceSteps.Select(item => new WorkflowStepResponse(item.Steps[0].TaskStepId, item.Sequence, item.Steps[0].Type,
                item.Name, JsonSerializer.SerializeToElement(new { sequence = item.Sequence.ToString(), type = item.Steps[0].Type, @params = new { }, output_mapping = new { }, transitions = new { }, policy = new { } }))).ToArray());
        var documents = new Mock<IWorkflowDocumentService>();
        documents.Setup(x => x.BuildRobotDocumentAsync(workflow.Id, execution_mode, It.IsAny<CancellationToken>())).ReturnsAsync(source);
        var facilities = new Mock<IFacilityGuidanceRepository>();
        facilities.Setup(x => x.GetFacilityAsync(facilityId, It.IsAny<CancellationToken>())).ReturnsAsync(
            missingEndpoint ? null : new FacilityGuidanceDetail(facilityId, "Room", "ROOM", null,
                new FacilityLocation(Guid.NewGuid(), "Map", 1, 1, new FacilityGuidanceEndpoint(Guid.NewGuid(), "Endpoint", 1.5, 2, 0)), []));
        var robot = new RobotCommands();
        var controller = new JobController(data.Object, documents.Object, robot, runtime.Object,
            Mock.Of<IBookGuidanceRepository>(), facilities.Object, Mock.Of<IHubContext<RobotHub>>(), Mock.Of<ILogger<JobController>>())
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };

        var result = await controller.Start(original.Id, new JobStartRequest(ExecutionMode: execution_mode), default);
        if (missingEndpoint)
        {
            Assert.IsType<BadRequestObjectResult>(result);
            Assert.Null(created);
            Assert.Empty(robot.Requests);
            Assert.Equal("Failed", original.Status);
            return;
        }
        if (simulation)
        {
            Assert.IsType<ConflictObjectResult>(result);
            Assert.NotNull(created);
            Assert.Empty(robot.Requests);
            return;
        }
        var accepted = Assert.IsType<AcceptedResult>(result);
        Assert.NotNull(created);
        Assert.NotEqual(original.Id, created!.Id);
        Assert.Equal(simulation ? "Pending" : cancelled ? "Cancelled" : "Failed", original.Status);
        Assert.Equal(created.Id.ToString(), JsonSerializer.SerializeToElement(accepted.Value).GetProperty("jobId").GetString());
        var sent = Assert.Single(robot.Requests, item => item.GetProperty("command").GetString() == "start_workflow");
        Assert.Equal(new[] { "backend_base_url", "command", "job_id", "steps" }, sent.EnumerateObject().Select(item => item.Name).OrderBy(name => name).ToArray());
        Assert.Equal(created.Id.ToString(), sent.GetProperty("job_id").GetString());
        Assert.Equal(4, sent.GetProperty("steps").GetArrayLength());
    }

    private sealed class RobotCommands : IRobotCommandClient
    {
        public List<JsonElement> Requests { get; } = [];
        public Task<JsonDocument> SendAsync<TRequest>(string execution_mode, TRequest request, CancellationToken cancellationToken = default, TimeSpan? responseTimeout = null)
        {
            var json = JsonSerializer.SerializeToElement(request);
            Requests.Add(json);
            return Task.FromResult(JsonDocument.Parse(json.GetProperty("command").GetString() == "preflight_workflow"
                ? "{\"status\":\"ok\"}" : "{\"status\":\"accepted\"}"));
        }
    }
}
