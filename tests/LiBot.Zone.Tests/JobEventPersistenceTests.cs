using LiBot.Domain.Job;
using LiBot.Domain.Workflow;
using LiBot.Infrastructure.Persistence;
using LiBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class JobEventPersistenceTests
{
    [Fact]
    public async Task RecordsIndependentEventsOnCurrentStepAndReadsTheirPayloads()
    {
        await using var db = CreateDb();
        var job = new Job("Patrol", null, Guid.NewGuid(), Guid.NewGuid());
        var jobId = job.Id;
        var task = new JobTask(jobId, Guid.NewGuid(), 1, "Patrol");
        task.UpdateExecutionState("{\"currentStep\":\"P2\",\"status\":\"RUNNING\"}");
        var firstStep = new JobStep(jobId, Guid.NewGuid(), 1, "MOVE", "{\"id\":\"P1\"}");
        var activeStep = new JobStep(jobId, Guid.NewGuid(), 2, "MOVE", "{\"id\":\"P2\"}");
        db.Jobs.Add(job);
        await new JobDataRepository(db).AddJobTaskAsync(task, default);
        db.JobSteps.AddRange(firstStep, activeStep);
        await db.SaveChangesAsync();
        var repository = new WorkflowDataRepository(db);

        var firstId = await repository.AppendJobStepDataAsync(jobId, "patrol_observation", "{\"category\":\"OBSTACLE\"}", default);
        var secondId = await repository.AppendJobStepDataAsync(jobId, "INVENTORY_SCAN", "plain text", default);
        var thirdId = await repository.AppendJobStepDataAsync(jobId, "PATROL_OBSERVATION", null, default);

        var events = await db.JobEvents.OrderBy(item => item.EventTimeUtc).ToListAsync();
        Assert.Equal(new[] { firstId, secondId, thirdId }, events.Select(item => item.Id));
        Assert.All(events, item => Assert.Equal(activeStep.Id, item.JobStepId));
        Assert.Equal(new[] { "{\"category\":\"OBSTACLE\"}", null },
            await repository.GetJobEventDataAsync(jobId, "patrol_observation", default));
        Assert.Equal(new[] { "plain text" }, await repository.GetJobEventDataAsync(jobId, "inventory_scan", default));
    }

    [Fact]
    public async Task WorkflowCallbacksRemainSeparateFromActionEvents()
    {
        await using var db = CreateDb();
        var job = new Job("Patrol", null, Guid.NewGuid(), Guid.NewGuid());
        var jobId = job.Id;
        var task = new JobTask(jobId, Guid.NewGuid(), 1, "Patrol");
        var step = new JobStep(jobId, Guid.NewGuid(), 1, "MOVE", "{\"id\":\"P1\"}");
        db.Jobs.Add(job);
        db.JobSteps.Add(step);
        db.JobEvents.Add(new JobEvent(step.Id, "MOVE", "{\"move_status\":\"COMPLETED\"}"));
        db.JobEvents.Add(new JobEvent(step.Id, "PATROL_OBSERVATION", "{\"category\":\"OBSTACLE\"}"));
        await db.SaveChangesAsync();

        var callbacks = await new JobDataRepository(db).GetWorkflowStepEventDataAsync(jobId, default);
        Assert.Equal(new[] { "{\"move_status\":\"COMPLETED\"}" }, callbacks);
    }

    [Theory]
    [InlineData("SEARCH_AND_GUIDE_TO_BOOK")]
    [InlineData("BOOKSHELF_INVENTORY")]
    public async Task SequenceOnlyStepPersistsCompletionAndOutput(string code)
    {
        await using var db = CreateDb();
        var workflow = new WorkflowDefinition("Workflow", null);
        workflow.SetCode(code);
        var job = new Job("Job", null, Guid.NewGuid(), workflow.Id);
        var step = new JobStep(job.Id, Guid.NewGuid(), 1, "MOVE", "{\"sequence\":\"1\",\"type\":\"MOVE\"}");
        db.Workflows.Add(workflow);
        db.Jobs.Add(job);
        db.JobSteps.Add(step);
        await db.SaveChangesAsync();
        var data = "{\"stepRunId\":\"run-1\",\"result\":{\"move_status\":\"COMPLETED\"}}";
        Assert.True(await new JobDataRepository(db).RecordWorkflowStepResultAsync(job.Id, "1", "STEP_COMPLETED", data, default));
        Assert.Equal("Completed", step.Status);
        var callback = Assert.Single(await new JobDataRepository(db).GetWorkflowStepEventDataAsync(job.Id, default));
        Assert.Contains("COMPLETED", callback);
    }

    [Fact]
    public async Task SimulationEventsRemainUnpersisted()
    {
        await using var db = CreateDb();
        var job = new Job("Simulation", null, Guid.NewGuid(), Guid.NewGuid());
        job.SetExecutionParameters("sim", null);
        var task = new JobTask(job.Id, Guid.NewGuid(), 1, "Simulation", "sim");
        var step = new JobStep(task.JobId, Guid.NewGuid(), 1, "MOVE", "{\"id\":\"P1\"}");
        db.Jobs.Add(job);
        db.JobSteps.Add(step);
        await db.SaveChangesAsync();
        await new WorkflowDataRepository(db).AppendJobStepDataAsync(task.JobId, "PATROL_OBSERVATION", "{}", default);
        Assert.Empty(await db.JobEvents.ToListAsync());
    }

    private static LiBotDbContext CreateDb() => new(new DbContextOptionsBuilder<LiBotDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
