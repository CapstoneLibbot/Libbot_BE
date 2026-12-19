using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using LiBot.Application.Models;
using LiBot.Application.Workflow;
using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Domain.Library;
using LiBot.Domain.Robot;
using LiBot.Domain.Workflow;
using LiBot.Infrastructure.Persistence;
using LiBot.Infrastructure.Repositories;
using LiBot.Infrastructure.Workflow;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class InventorySqlIntegrationTests
{
    [Fact]
    public async Task SqlJobPersistsScansDetailsAndIndependentPartialReport()
    {
        var connection = Environment.GetEnvironmentVariable("LIBOT_INVENTORY_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection)) return;
        var database = new SqlConnectionStringBuilder(connection).InitialCatalog;
        if (!System.Text.RegularExpressions.Regex.IsMatch(database, "^LiBotInventoryValidation_[a-f0-9]{12}$"))
            throw new InvalidOperationException("SQL inventory integration tests require an isolated validation database.");
        var options = new DbContextOptionsBuilder<LiBotDbContext>().UseSqlServer(connection).Options;
        await using var db = new LiBotDbContext(options);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var floor = new Floor("Test " + suffix, 7000 + Random.Shared.Next(1000));
        var map = new LibraryMap("Map " + suffix, floor.Id);
        var aisle = new Aisle(floor.Id, "Aisle " + suffix);
        var pointA = new Endpoint(map.Id, "A " + suffix, 0, 0);
        var pointB = new Endpoint(map.Id, "B " + suffix, 1, 0);
        var shelfA = new Shelf(aisle.Id, "A " + suffix);
        var shelfB = new Shelf(aisle.Id, "B " + suffix);
        db.AddRange(
            new ShelfAnchor(shelfA.Id, map.Id, pointA.Id, pointA.Id),
            new ShelfAnchor(shelfB.Id, map.Id, pointB.Id, pointB.Id));
        var a1 = new ShelfLevel(shelfA.Id, 1); var a2 = new ShelfLevel(shelfA.Id, 2);
        var b1 = new ShelfLevel(shelfB.Id, 1); var b2 = new ShelfLevel(shelfB.Id, 2);
        var book = new Book("ISBN-" + suffix, "Test", "Author");
        var first = new BookItem(book.Id, "A-" + suffix, a1.Id, a1.Id);
        var second = new BookItem(book.Id, "B-" + suffix, b1.Id, b1.Id);
        var model = new LiBot.Domain.Robot.RobotModel(
            "LIBBOT-M1-" + suffix,
            LiBot.Domain.Robot.RobotModel.DefaultCapabilitiesJson,
            LiBot.Domain.Robot.RobotModel.DefaultParamsJson);
        var robot = new Robot(model.Id, "Robot " + suffix, "SERIAL-" + suffix);
        var workflow = new WorkflowDefinition("Inventory " + suffix, null);
        workflow.SetCode("BOOKSHELF_INVENTORY"); workflow.SetActive(true);
        var selector = new WorkflowStep(workflow.Id, "Select", "PROCESS_DATA", "{}", 1);
        db.Floors.Add(floor); db.Maps.Add(map); db.Aisles.Add(aisle); db.Endpoints.AddRange(pointA, pointB);
        db.Shelves.AddRange(shelfA, shelfB); db.ShelfLevels.AddRange(a1, a2, b1, b2);
        db.Books.Add(book); db.BookItems.AddRange(first, second); db.RobotModels.Add(model); db.Robots.Add(robot);
        db.Workflows.Add(workflow); db.TaskSteps.Add(selector);
        await db.SaveChangesAsync();

        var repository = new InventoryWorkflowRepository(db);
        var shelves = await repository.ResolveScopeAsync(floor.Id, map.Id, [shelfA.Id, shelfB.Id], default);
        var reverse = await repository.ResolveScopeAsync(floor.Id, map.Id, [shelfB.Id, shelfA.Id], default);
        Assert.Equal(new[] { shelfB.Id, shelfA.Id }, reverse.Select(item => item.ShelfId));
        var configuration = JsonSerializer.SerializeToElement(new { id = "1", type = "PROCESS_DATA", name = "Select",
            @params = new { action = "ADVANCE_INVENTORY_SCOPE", payload = new { shelves } },
            output_mapping = new Dictionary<string, string> { ["data.selected_shelf"] = "selected_shelf" },
            transitions = new { }, policy = new { } });
        var document = new RobotWorkflowDocument(1, workflow.Id, workflow.Name, workflow.Code!,
            [new RobotWorkflowTaskDocument(selector.Id, 1, "Select", null,
                [new RobotWorkflowStepDocument(selector.Id, 1, "PROCESS_DATA", configuration)])]);
        var scope = JsonSerializer.SerializeToElement(new { floor_id = floor.Id, map_id = map.Id,
            target_shelves = new[] { shelfA.Id, shelfB.Id }, scope_type = "SHELVES" });
        var jobData = new JobDataRepository(db);
        var job = new Job("Inventory", null, robot.Id, workflow.Id);
        await jobData.CreateJobAsync(job, document, scope.GetRawText(), default);
        Assert.False(await db.InventoryReports.AnyAsync(item => item.JobId == job.Id));
        await repository.InitializeReportAsync(job.Id, JsonSerializer.SerializeToElement(shelves), default);
        var initialReport = await db.InventoryReports.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal(2, await db.InventoryReportDetails.CountAsync(item => item.ReportId == initialReport.Id && item.Status == InventoryReportDetailStatus.Process));
        job.Start(); await db.SaveChangesAsync();
        var service = new InventoryWorkflowService(repository);
        var payloadA = JsonSerializer.SerializeToElement(new { shelf_id = shelfA.Id,
            scanned_items = new[] { new { qr_code = second.Barcode, level_number = 1, is_tilted = false } } });
        var requestA = new InventoryWorkflowActionRequest(job.Id, "VERIFY_BOOK", payloadA, "shelf-a");
        var payloadB = JsonSerializer.SerializeToElement(new { shelf_id = shelfB.Id,
            scanned_items = new[] { new { qr_code = first.Barcode, level_number = 1, is_tilted = true } } });
        var robotRoot = Environment.GetEnvironmentVariable("LIBOT_ROBOT_ROOT");
        if (string.IsNullOrWhiteSpace(robotRoot))
        {
            await service.ExecuteAsync(requestA, default);
            await service.ExecuteAsync(requestA, default);
            await service.ExecuteAsync(new InventoryWorkflowActionRequest(job.Id, "VERIFY_BOOK", payloadB, "shelf-b"), default);
        }
        else
        {
            var requests = await RunRobotOverHttpAsync(robotRoot, job.Id, shelves, first.Barcode, second.Barcode, service);
            Assert.Equal(2, requests.Count);
            await service.ExecuteAsync(requests[0], default);
        }
        var report = await service.FinalizeAsync(job.Id, scope, true, default);
        job.Complete(); await jobData.SetJobTaskStatusesAsync(job.Id, "Completed", default);
        db.ChangeTracker.Clear();
        var stored = await db.InventoryReports.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal(InventoryReportStatus.Complete, stored.Status);
        Assert.Equal(2, stored.TotalBooksScanned); Assert.Equal(2, stored.TotalMisplaced);
        Assert.Equal(0, stored.TotalMissing); Assert.Equal(1, stored.TotalTilted);
        Assert.Equal(2, await db.InventoryReportDetails.CountAsync(item => item.ReportId == stored.Id));
        Assert.Equal(2, (await repository.GetJobEventDataAsync(job.Id, "INVENTORY_SCAN", default)).Count);
        Assert.Equal(2, report.TotalMisplaced);

        var partialJob = new Job("Inventory partial", null, robot.Id, workflow.Id);
        await jobData.CreateJobAsync(partialJob, document, scope.GetRawText(), default);
        await repository.InitializeReportAsync(partialJob.Id, JsonSerializer.SerializeToElement(shelves), default);
        partialJob.Start(); await db.SaveChangesAsync();
        await service.ExecuteAsync(new InventoryWorkflowActionRequest(partialJob.Id, "VERIFY_BOOK", payloadA, "shelf-a"), default);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        partialJob = (await jobData.GetJobAsync(partialJob.Id, true, default))!;
        Assert.Contains(partialJob.Id, await jobData.GetRunningJobIdsAsync(default));
        await service.FinalizeAsync(partialJob.Id, scope, false, default);
        partialJob.Fail();
        await jobData.SetJobTaskStatusesAsync(partialJob.Id, "Failed", default);
        db.ChangeTracker.Clear();
        var partial = await db.InventoryReports.SingleAsync(item => item.JobId == partialJob.Id);
        Assert.NotEqual(stored.Id, partial.Id);
        Assert.Equal(InventoryReportStatus.PartiallyCompleted, partial.Status);
        Assert.Equal(0, partial.TotalMissing);
        using var partialData = JsonDocument.Parse(partial.Data!);
        Assert.False(partialData.RootElement.GetProperty("scopeComplete").GetBoolean());

        var emptyJob = new Job("Inventory cancelled before scanning", null, robot.Id, workflow.Id);
        await jobData.CreateJobAsync(emptyJob, document, scope.GetRawText(), default);
        await repository.InitializeReportAsync(emptyJob.Id, JsonSerializer.SerializeToElement(shelves), default);
        await service.FinalizeAsync(emptyJob.Id, scope, false, default);
        emptyJob.Cancel(); await jobData.SetJobTaskStatusesAsync(emptyJob.Id, "Cancelled", default);
        db.ChangeTracker.Clear();
        var emptyReport = await db.InventoryReports.SingleAsync(item => item.JobId == emptyJob.Id);
        Assert.Equal(InventoryReportStatus.PartiallyCompleted, emptyReport.Status);
        Assert.Equal(0, emptyReport.TotalBooksScanned);
        using var emptyData = JsonDocument.Parse(emptyReport.Data!);
        Assert.All(emptyData.RootElement.GetProperty("details").GetProperty("shelves").EnumerateArray(),
            item => Assert.Equal("NOT_COMPLETED", item.GetProperty("inventory_status").GetString()));
    }

    private static async Task<List<InventoryWorkflowActionRequest>> RunRobotOverHttpAsync(string robotRoot, Guid jobId,
        IReadOnlyList<InventoryShelfScopeRecord> shelves, string firstCode, string secondCode,
        InventoryWorkflowService service)
    {
        var steps = WorkflowTemplates.All.Single(template => template.Id == "bookshelf-inventory").Steps
            .Select(step => JsonNode.Parse(step.Configuration.GetRawText())!.AsObject()).ToArray();
        steps[0]["params"]!["payload"]!["shelves"] = JsonSerializer.SerializeToNode(shelves);
        var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var requests = new List<InventoryWorkflowActionRequest>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var serve = Task.Run(async () =>
        {
            for (var index = 0; index < 2; index++)
            {
                var context = await listener.GetContextAsync().WaitAsync(timeout.Token);
                using var reader = new StreamReader(context.Request.InputStream);
                var body = await reader.ReadToEndAsync(timeout.Token);
                var request = JsonSerializer.Deserialize<InventoryWorkflowActionRequest>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                requests.Add(request);
                var response = await service.ExecuteAsync(request, timeout.Token);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(response);
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/json";
                await context.Response.OutputStream.WriteAsync(bytes, timeout.Token);
                context.Response.Close();
            }
        });
        var process = new Process { StartInfo = new ProcessStartInfo("python")
        {
            WorkingDirectory = robotRoot, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        } };
        process.StartInfo.ArgumentList.Add(Path.Combine(robotRoot, "tests", "inventory_sql_wire_runner.py"));
        process.StartInfo.Environment["PYTHONPATH"] = Path.Combine(robotRoot, "robot_app");
        process.Start();
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { job_id = jobId, url = $"http://127.0.0.1:{port}",
            steps, frames = new[] {
                new[] { new { qr_code = secondCode, level_number = 1, is_tilted = false } },
                new[] { new { qr_code = firstCode, level_number = 1, is_tilted = true } }
            } }));
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        var stdout = await output;
        var stderr = await error;
        Assert.True(process.ExitCode == 0, $"Robot workflow failed: {stdout} {stderr}");
        await serve;
        return requests;
    }
}
