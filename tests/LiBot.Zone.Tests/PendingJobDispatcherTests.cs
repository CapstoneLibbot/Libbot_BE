using System.Reflection;
using LiBot.Api.Services;
using LiBot.Domain.Job;
using System.Text.Json;
using LiBot.Api.Hubs;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services.Robot;
using LiBot.Application.Services.Workflow;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public class PendingJobDispatcherTests
{
    [Fact]
    public async Task CompletionRequestStartsHighestPriorityForSameRobotAndRuntime()
    {
        var robot = Guid.NewGuid();
        var workflow = Guid.NewGuid();
        var wanted = NewJob(robot, workflow, 3, DateTime.UtcNow.AddHours(-2));
        var lower = NewJob(robot, workflow, 1, DateTime.UtcNow.AddHours(-4));
        var otherRobot = NewJob(Guid.NewGuid(), workflow, 4, DateTime.UtcNow.AddHours(-5));
        var task = new JobTask(wanted.Id, workflow, 1, "queued", "real");
        var configuration = JsonSerializer.SerializeToElement(new { sequence = "1", type = "END", @params = new { } });
        var document = new RobotWorkflowDocument(1, workflow, "workflow", "GENERAL", "real",
            [new RobotWorkflowTaskDocument(Guid.NewGuid(), 1, "workflow", null,
                [new RobotWorkflowStepDocument(Guid.NewGuid(), 1, "END", configuration)])]);
        var data = new Mock<IJobDataService>();
        data.Setup(x => x.GetNonTerminalJobsAsync("real", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Job[] { lower, wanted, otherRobot });
        data.Setup(x => x.GetJobAsync(wanted.Id, true, It.IsAny<CancellationToken>())).ReturnsAsync(wanted);
        data.Setup(x => x.GetTaskAsync(wanted.Id, true, It.IsAny<CancellationToken>())).ReturnsAsync(task);
        data.Setup(x => x.GetRobotWorkflowDocumentAsync(wanted.Id, It.IsAny<CancellationToken>())).ReturnsAsync(document);
        var runtime = new Mock<IRobotRuntimeService>();
        runtime.Setup(x => x.Get("real")).Returns(new RobotRuntimeResponse("real", "real", "real", true, false, true, false, false, null, null, null));
        var robotClient = new RobotCommands();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(data.Object);
        services.AddSingleton(runtime.Object);
        services.AddSingleton<IRobotCommandClient>(robotClient);
        services.AddSingleton(Mock.Of<IWorkflowDocumentService>());
        services.AddSingleton(Mock.Of<IBookGuidanceRepository>());
        services.AddSingleton(Mock.Of<IFacilityGuidanceRepository>());
        services.AddSingleton(Mock.Of<IHubContext<RobotHub>>());
        await using var provider = services.BuildServiceProvider();
        var dispatcher = new PendingJobDispatcher(provider.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().Build(), Mock.Of<ILogger<PendingJobDispatcher>>());
        await dispatcher.StartAsync(default);
        try
        {
            dispatcher.RequestDispatch(robot, "real", "http://robot-backend:5205");
            var started = await robotClient.Started.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(wanted.Id.ToString(), started.GetProperty("job_id").GetString());
            Assert.Equal("Running", wanted.Status);
            Assert.Equal("Pending", lower.Status);
            Assert.Equal("Pending", otherRobot.Status);
        }
        finally { await dispatcher.StopAsync(default); }
    }

    [Fact]
    public void ChoosesHighestPriorityThenOldestPendingJob()
    {
        var robot = Guid.NewGuid();
        var workflow = Guid.NewGuid();
        var oldLow = NewJob(robot, workflow, 1, DateTime.UtcNow.AddHours(-5));
        var newHigh = NewJob(robot, workflow, 3, DateTime.UtcNow.AddHours(-1));
        var oldHigh = NewJob(robot, workflow, 3, DateTime.UtcNow.AddHours(-3));
        var running = NewJob(robot, workflow, 4, DateTime.UtcNow.AddHours(-4));
        running.Start();
        var selector = typeof(PendingJobDispatcher).GetMethod("SelectNextJob", BindingFlags.NonPublic | BindingFlags.Static)!;
        var selected = (Job?)selector.Invoke(null, [new[] { oldLow, newHigh, running, oldHigh }, "real"]);
        Assert.Same(oldHigh, selected);
        Assert.Null(selector.Invoke(null, [new[] { running }, "real"]));
        var defaultNormal = NewJob(robot, workflow, 0, DateTime.UtcNow.AddHours(-3));
        var explicitNormal = NewJob(robot, workflow, 2, DateTime.UtcNow.AddHours(-1));
        Assert.Same(defaultNormal, selector.Invoke(null, [new[] { explicitNormal, defaultNormal }, "real"]));
    }

    private static Job NewJob(Guid robot, Guid workflow, int priority, DateTime created)
    {
        var job = new Job("queued", null, robot, workflow, priority: priority);
        typeof(Job).GetProperty(nameof(Job.CreatedAtUtc))!.SetValue(job, created);
        return job;
    }

    private sealed class RobotCommands : IRobotCommandClient
    {
        public TaskCompletionSource<JsonElement> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<JsonDocument> SendAsync<TRequest>(string execution_mode, TRequest request,
            CancellationToken cancellationToken = default, TimeSpan? responseTimeout = null)
        {
            var payload = JsonSerializer.SerializeToElement(request);
            var command = payload.GetProperty("command").GetString();
            if (command == "start_workflow") Started.TrySetResult(payload);
            return Task.FromResult(JsonDocument.Parse(command == "preflight_workflow" ? "{\"status\":\"ok\"}" : "{\"status\":\"accepted\"}"));
        }
    }
}
