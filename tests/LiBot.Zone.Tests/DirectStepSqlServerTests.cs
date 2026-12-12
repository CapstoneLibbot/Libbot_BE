using LiBot.Domain.Job;
using LiBot.Domain.Workflow;
using LiBot.Application.Models;
using LiBot.Application.Services;
using System.Text.Json;
using LiBot.Application.Workflow;
using LiBot.Infrastructure.Persistence;
using LiBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class DirectStepSqlServerTests
{
    [Fact]
    public async Task GuidanceCallbacksRejectOldIdBasedSteps()
    {
        var connectionString = Environment.GetEnvironmentVariable("LIBOT_TEST_SQL_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var db = new LiBotDbContext(new DbContextOptionsBuilder<LiBotDbContext>()
            .UseSqlServer(connectionString).Options);
        var workflow = await db.Workflows.AsNoTracking().FirstAsync(item => item.Code == "SEARCH_AND_GUIDE_TO_BOOK" && item.Status == LiBot.Domain.Enums.WorkflowStatus.Active);
        var robotId = await db.Robots.Select(item => item.Id).FirstAsync();
        var source = await new WorkflowDocumentService(new LiBot.Infrastructure.Workflow.WorkflowDocumentRepository(db))
            .BuildRobotDocumentAsync(workflow.Id, "real", default);
        var job = new Job("Legacy guidance rejection test", null, robotId, workflow.Id);
        var repository = new JobDataRepository(db);
        try
        {
            await repository.CreateJobAsync(job, source!, "real", "{}", default);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                repository.RecordWorkflowStepResultAsync(job.Id, "1", "STEP_COMPLETED", "{}", default));
        }
        finally
        {
            db.ChangeTracker.Clear();
            var persisted = await db.Jobs.FirstOrDefaultAsync(item => item.Id == job.Id);
            if (persisted is not null) await repository.DeleteJobAsync(persisted, default);
        }
    }

    [Fact]
    public async Task SequenceCallbackUpdatesGuidanceJobStep()
    {
        var connectionString = Environment.GetEnvironmentVariable("LIBOT_TEST_SQL_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var db = new LiBotDbContext(new DbContextOptionsBuilder<LiBotDbContext>()
            .UseSqlServer(connectionString).Options);
        var workflow = await db.Workflows.AsNoTracking().FirstAsync(item => item.Code == "SEARCH_AND_GUIDE_TO_BOOK" && item.Status == LiBot.Domain.Enums.WorkflowStatus.Active);
        var robotId = await db.Robots.Select(item => item.Id).FirstAsync();
        var source = await new WorkflowDocumentService(new LiBot.Infrastructure.Workflow.WorkflowDocumentRepository(db))
            .BuildRobotDocumentAsync(workflow.Id, "real", default);
        var document = GuidanceWireDocument.Prepare(source!, 1.5, 2, 0);
        var job = new Job("Guidance sequence integration test", null, robotId, workflow.Id);
        var repository = new JobDataRepository(db);
        try
        {
            await repository.CreateJobAsync(job, document, "real", "{}", default);
            Assert.True(await repository.RecordWorkflowStepResultAsync(job.Id, "1", "STEP_COMPLETED", "{}", default));
            var steps = await db.JobSteps.Where(item => item.JobId == job.Id).OrderBy(item => item.Sequence).ToListAsync();
            Assert.Equal(4, steps.Count);
            Assert.Equal("Completed", steps[0].Status);
            Assert.Equal("Pending", steps[1].Status);
            Assert.Equal("1", JsonDocument.Parse(steps[0].Configuration).RootElement.GetProperty("sequence").GetString());
        }
        finally
        {
            db.ChangeTracker.Clear();
            var persisted = await db.Jobs.FirstOrDefaultAsync(item => item.Id == job.Id);
            if (persisted is not null) await repository.DeleteJobAsync(persisted, default);
        }
    }

    [Fact]
    public async Task WorkflowManagementAcceptsDirectSteps()
    {
        var connectionString = Environment.GetEnvironmentVariable("LIBOT_TEST_SQL_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var db = new LiBotDbContext(new DbContextOptionsBuilder<LiBotDbContext>()
            .UseSqlServer(connectionString).Options);
        var repository = new WorkflowRepository(db);
        var service = new WorkflowManagementService(repository,
            new WorkflowDocumentService(new LiBot.Infrastructure.Workflow.WorkflowDocumentRepository(db)));
        var request = new WorkflowWriteRequest("Direct API test", null, "GENERAL", null, LiBot.Domain.Enums.WorkflowStatus.Inactive, Steps:
        [new WorkflowStepWriteRequest(1, "END", "Finish", JsonSerializer.SerializeToElement(new { result_status = "SUCCEEDED" }))]);
        var created = await service.CreateAsync(request, default);
        Assert.NotNull(created.Value);
        try
        {
            Assert.Single(created.Value!.Steps);
            Assert.Equal("Finish", created.Value.Steps[0].Name);
            var stored = await db.TaskSteps.AsNoTracking().SingleAsync(item => item.WorkflowId == created.Value.Id);
            Assert.Equal("Finish", stored.Name);
        }
        finally
        {
            db.ChangeTracker.Clear();
            await repository.DeleteAsync(created.Value!.Id, default);
        }
    }

    [Fact]
    public async Task JobCreationCallbackRetryAndDeletionUseDirectSteps()
    {
        var connectionString = Environment.GetEnvironmentVariable("LIBOT_TEST_SQL_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var db = new LiBotDbContext(new DbContextOptionsBuilder<LiBotDbContext>()
            .UseSqlServer(connectionString).Options);
        var robotId = await db.Robots.Select(item => item.Id).FirstAsync();
        var workflow = new WorkflowDefinition("Direct step execution test", null);
        var step = new WorkflowStep(workflow.Id, "End", "END", "{\"id\":\"end\",\"name\":\"End\",\"type\":\"END\"}", 1);
        db.Workflows.Add(workflow);
        db.TaskSteps.Add(step);
        await db.SaveChangesAsync();
        var job = new Job("Direct step execution test", null, robotId, workflow.Id);
        var repository = new JobDataRepository(db);
        try
        {
            var document = await new LiBot.Application.Services.WorkflowDocumentService(
                new LiBot.Infrastructure.Workflow.WorkflowDocumentRepository(db))
                .BuildRobotDocumentAsync(workflow.Id, "real", default);
            await repository.CreateJobAsync(job, document!, "real", "{\"scope_type\":\"SHELVES\"}", default);
            Assert.True(await repository.RecordWorkflowStepResultAsync(job.Id, "end", "STEP_COMPLETED", "{}", default));
            Assert.Equal("Completed", (await db.JobSteps.SingleAsync(item => item.JobId == job.Id)).Status);
            Assert.Single(await repository.GetWorkflowStepEventDataAsync(job.Id, default));
            await repository.PrepareJobForRetryAsync(job.Id, default);
            Assert.Equal("Pending", (await db.JobSteps.SingleAsync(item => item.JobId == job.Id)).Status);
        }
        finally
        {
            db.ChangeTracker.Clear();
            var persisted = await db.Jobs.FirstOrDefaultAsync(item => item.Id == job.Id);
            if (persisted is not null) await repository.DeleteJobAsync(persisted, default);
            db.TaskSteps.RemoveRange(db.TaskSteps.Where(item => item.WorkflowId == workflow.Id));
            db.Workflows.Remove(workflow);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task JobAndWorkflowStepsPersistWithoutTaskTables()
    {
        var connectionString = Environment.GetEnvironmentVariable("LIBOT_TEST_SQL_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var db = new LiBotDbContext(new DbContextOptionsBuilder<LiBotDbContext>()
            .UseSqlServer(connectionString).Options);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var robotId = await db.Robots.Select(item => item.Id).FirstAsync();
        var workflow = new WorkflowDefinition("Direct step integration test", null);
        var workflowStep = new WorkflowStep(workflow.Id, "Test step", "END", "{\"id\":\"end\",\"name\":\"Test step\",\"type\":\"END\"}", 1);
        var job = new Job("Direct step integration test", null, robotId, workflow.Id);
        job.SetExecutionParameters("real", "{\"target_shelves\":[]}");
        var jobStep = new JobStep(job.Id, workflowStep.Id, 1, "END", workflowStep.Configuration);
        db.Workflows.Add(workflow);
        db.TaskSteps.Add(workflowStep);
        db.Jobs.Add(job);
        db.JobSteps.Add(jobStep);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var source = await new LiBot.Infrastructure.Workflow.WorkflowDocumentRepository(db)
            .GetDocumentSourceAsync(workflow.Id, default);
        Assert.Single(source!.Steps);
        Assert.Equal(workflowStep.Id, source.Steps[0].Id);
        var workflowDocument = await new LiBot.Application.Services.WorkflowDocumentService(
            new LiBot.Infrastructure.Workflow.WorkflowDocumentRepository(db))
            .BuildRobotDocumentAsync(workflow.Id, "real", default);
        Assert.Single(workflowDocument!.Steps);
        var document = await new JobDataRepository(db).GetRobotWorkflowDocumentAsync(job.Id, default);
        Assert.Single(document!.Steps);
        Assert.Equal("real", document.ExecutionMode);
        Assert.Equal(job.ScopeContext, await new JobDataRepository(db).GetInitialContextAsync(job.Id, default));
        var reportId = await new InventoryWorkflowRepository(db).SaveInventoryReportAsync(job.Id, "IGNORED",
            0, 0, 0, 0, 0, "{\"totalLeaningBookDetections\":2,\"scopeComplete\":true}", default);
        var report = await db.InventoryReports.SingleAsync(item => item.Id == reportId);
        Assert.Equal(job.ScopeContext, report.ScopeContext);
        Assert.Equal(2, report.TotalTilted);
        Assert.Equal(LiBot.Domain.Enums.InventoryReportStatus.Process, report.Status);
        await transaction.RollbackAsync();
    }
}
