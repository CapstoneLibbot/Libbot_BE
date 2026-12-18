using LiBot.Api.Controllers;
using LiBot.Api.Hubs;
using LiBot.Api.Services;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services;
using LiBot.Application.Services.Robot;
using LiBot.Application.Services.Workflow;
using LiBot.Domain.Job;
using LiBot.Domain.Workflow;
using LiBot.Infrastructure.Persistence;
using LiBot.Infrastructure.Repositories;
using LiBot.Infrastructure.BackgroundJobs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public class ChargingCompletionTests
{
    [Theory]
    [InlineData(SystemWorkflowCodes.RobotReturnAndCharging, "SUCCEEDED", "Running", false)]
    [InlineData(SystemWorkflowCodes.RobotReturnAndCharging, "SUCCEEDED", "Running", true)]
    [InlineData(SystemWorkflowCodes.RobotReturnAndCharging, "FAILED", "Failed", false)]
    [InlineData(SystemWorkflowCodes.RobotReturnAndCharging, "CANCELLED", "Cancelled", true)]
    [InlineData(SystemWorkflowCodes.LibraryPatrol, "SUCCEEDED", "Completed", false)]
    public async Task CompletionPreservesOnlySuccessfulChargingJob(string workflowCode, string result, string expected, bool stateCallback)
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new LiBotDbContext(options);
        var workflow = new WorkflowDefinition("workflow", null);
        workflow.SetCode(workflowCode);
        var job = new Job("job", null, Guid.NewGuid(), workflow.Id);
        job.Start();
        var step = new JobStep(job.Id, Guid.NewGuid(), 1, "END", "{\"id\":\"1\"}");
        db.Workflows.Add(workflow);
        db.Jobs.Add(job);
        db.JobSteps.Add(step);
        await db.SaveChangesAsync();
        var data = new JobDataService(new JobDataRepository(db));
        var task = await data.GetTaskAsync(job.Id, true, default);
        task!.Start();
        var clients = new Mock<IHubClients>();
        clients.SetupGet(item => item.All).Returns(Mock.Of<IClientProxy>());
        var hub = new Mock<IHubContext<RobotHub>>();
        hub.SetupGet(item => item.Clients).Returns(clients.Object);
        var queue = new Mock<IPendingJobDispatcher>();
        var controller = new JobController(data, Mock.Of<IWorkflowDocumentService>(), Mock.Of<IRobotCommandClient>(),
            Mock.Of<IRobotRuntimeService>(), Mock.Of<IBookGuidanceRepository>(), Mock.Of<IFacilityGuidanceRepository>(),
            hub.Object, Mock.Of<ILogger<JobController>>(), pendingJobs: queue.Object)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };

        var stepResult = await controller.UpdateExecutionState(job.Id,
            new JobExecutionStateRequest("real", "STEP_COMPLETED", StepId: "1", StepRunId: "run-1"), default);
        Assert.IsType<AcceptedResult>(stepResult);
        Assert.Equal("Completed", step.Status);
        var completion = stateCallback
            ? await controller.UpdateExecutionState(job.Id, new JobExecutionStateRequest("real", result), default)
            : await controller.CompleteExecution(job.Id, new JobExecutionCompletionRequest(result), default);
        Assert.IsType<AcceptedResult>(completion);
        Assert.Equal(expected, job.Status);
        queue.Verify(item => item.RequestDispatch(job.RobotId, "real", It.IsAny<string>()),
            workflowCode == SystemWorkflowCodes.LibraryPatrol && result == "SUCCEEDED" ? Times.Once : Times.Never);
        Assert.Single(await db.JobEvents.ToListAsync(), item => item.EventType == "END");

        if (workflowCode == SystemWorkflowCodes.RobotReturnAndCharging && result == "SUCCEEDED")
        {
            Assert.Null(job.CompletedAtUtc);
            await controller.CompleteExecution(job.Id, new JobExecutionCompletionRequest("SUCCEEDED"), default);
            Assert.Single(await db.JobEvents.ToListAsync(), item => item.EventType == "CHARGING_WORKFLOW_COMPLETED");
            Assert.Equal("Running", job.Status);

            // Recreate volatile execution state as after a backend restart, with a stale start time.
            var restartedTask = new JobTask(job.Id, workflow.Id, 1, "charging");
            restartedTask.Start(DateTime.UtcNow.AddHours(-2));
            await data.AddJobTaskAsync(restartedTask, default);
            var monitor = new JobTimeoutMonitor(Mock.Of<IServiceScopeFactory>(), Mock.Of<IRobotRuntimeService>(),
                Mock.Of<IRobotCommandClient>(), Mock.Of<ILogger<JobTimeoutMonitor>>());
            var process = typeof(JobTimeoutMonitor).GetMethod("ProcessJobAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            await (Task)process.Invoke(monitor, [job.Id, data, CancellationToken.None])!;
            Assert.Equal("Running", job.Status);
            Assert.Null(restartedTask.ExecutionState);

            var completionAfterConfirmation = await controller.Complete(job.Id, default);
            Assert.IsType<NoContentResult>(completionAfterConfirmation);
            Assert.Equal("Completed", job.Status);
            queue.Verify(item => item.RequestDispatch(job.RobotId, "real", It.IsAny<string>()), Times.Once);
            await controller.Complete(job.Id, default);
            queue.Verify(item => item.RequestDispatch(job.RobotId, "real", It.IsAny<string>()), Times.Once);
        }
    }
}
