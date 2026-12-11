using System.Text.Json.Nodes;
using LiBot.Application.Models;
using LiBot.Application.Services;
using LiBot.Application.Services.Workflow;
using LiBot.Application.Workflow;
using LiBot.Domain.Library;
using LiBot.Domain.Workflow;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class InventoryDispatchWorkflowTests
{
    [Fact]
    public void NewInventoryTemplateMovesThenScansInBursts()
    {
        var move = InventoryTemplate().Steps.Single(step => step.Name == "MOVE_TO_INVENTORY_SHELF");
        Assert.False(move.Configuration.GetProperty("params").TryGetProperty("_inventory_shelf_scan", out _));
        var next = move.Configuration.GetProperty("transitions").GetProperty("on_success").GetString();
        var scan = InventoryTemplate().Steps.Single(step => step.Configuration.GetProperty("id").GetString() == next);
        Assert.Equal("SCAN", scan.Type);
        var parameters = scan.Configuration.GetProperty("params");
        Assert.Equal("SWEEP_AND_SCAN_SHELF", parameters.GetProperty("operation").GetString());
        Assert.False(parameters.GetProperty("continuous").GetBoolean());
        Assert.Equal(3, parameters.GetProperty("burst_frames").GetInt32());
    }

    [Fact]
    public async Task DispatchPreservesShelfTargetAndExplicitScanTransition()
    {
        var source = CreateSource("BOOKSHELF_INVENTORY", null);
        var service = new WorkflowDocumentService(new Repository(source));
        var document = await service.BuildRobotDocumentAsync(source.Workflow.Id, "sim", default);
        var move = document!.Steps.Single(step => step.GetProperty("name").GetString() == "MOVE_TO_INVENTORY_SHELF");
        Assert.False(move.GetProperty("params").TryGetProperty("_inventory_shelf_scan", out _));
        Assert.Equal("${current_shelf.endpoint}", move.GetProperty("params").GetProperty("target").GetString());
        Assert.Equal("I50", move.GetProperty("transitions").GetProperty("on_success").GetString());
        var savedMove = source.Steps.Single(step => step.Configuration.Contains("MOVE_TO_INVENTORY_SHELF"));
        Assert.DoesNotContain("_inventory_shelf_scan", savedMove.Configuration);
    }

    [Fact]
    public async Task ExplicitOptOutAndOtherWorkflowTypesRemainUnchanged()
    {
        var disabled = CreateSource("BOOKSHELF_INVENTORY", false);
        var disabledDocument = await new WorkflowDocumentService(new Repository(disabled))
            .BuildRobotDocumentAsync(disabled.Workflow.Id, "sim", default);
        var disabledMove = disabledDocument!.Steps.Single(step => step.GetProperty("name").GetString() == "MOVE_TO_INVENTORY_SHELF");
        Assert.False(disabledMove.GetProperty("params").GetProperty("_inventory_shelf_scan").GetBoolean());

        var other = CreateSource("GENERAL", null);
        var otherDocument = await new WorkflowDocumentService(new Repository(other))
            .BuildRobotDocumentAsync(other.Workflow.Id, "sim", default);
        var otherMove = otherDocument!.Steps.Single(step => step.GetProperty("name").GetString() == "MOVE_TO_INVENTORY_SHELF");
        Assert.False(otherMove.GetProperty("params").TryGetProperty("_inventory_shelf_scan", out _));
    }

    [Fact]
    public async Task DispatchPreservesScanOperationWhenTaskIsRenamed()
    {
        var source = CreateSource("BOOKSHELF_INVENTORY", null);
        var scan = source.Tasks.Single(task => task.Name == "SWEEP_AND_SCAN_SHELF");
        scan.Update(scan.SequenceNumber, "OTHER_SCAN", scan.Description);
        var document = await new WorkflowDocumentService(new Repository(source))
            .BuildRobotDocumentAsync(source.Workflow.Id, "sim", default);
        var renamedTask = document!.Tasks.Single(task => task.Name == "OTHER_SCAN");
        var step = Assert.Single(renamedTask.Steps);
        Assert.Equal("SCAN", step.Type);
        Assert.Equal("SWEEP_AND_SCAN_SHELF", step.Configuration.GetProperty("params").GetProperty("operation").GetString());
    }

    private static WorkflowTemplateResponse InventoryTemplate() =>
        WorkflowTemplates.All.Single(item => item.Id == "bookshelf-inventory");

    private static WorkflowDocumentSource CreateSource(string type, bool? scanEnabled)
    {
        var workflow = new WorkflowDefinition("Inventory", null);
        workflow.SetType(type == "BOOKSHELF_INVENTORY" ? "SYSTEM" : type);
        if (type == "BOOKSHELF_INVENTORY") workflow.SetCode(type);
        var tasks = new List<WorkflowTask>();
        var steps = new List<TaskStep>();
        foreach (var template in InventoryTemplate().Steps)
        {
            var task = new WorkflowTask(workflow.Id, template.Sequence, template.Name);
            var config = JsonNode.Parse(template.Configuration.GetRawText())!;
            if (template.Name == "MOVE_TO_INVENTORY_SHELF")
            {
                var parameters = config["params"]!.AsObject();
                if (scanEnabled is null) parameters.Remove("_inventory_shelf_scan");
                else parameters["_inventory_shelf_scan"] = scanEnabled.Value;
            }
            tasks.Add(task);
            steps.Add(new TaskStep(task.Id, template.Type, config.ToJsonString()));
        }
        return new WorkflowDocumentSource(workflow, tasks, steps);
    }

    private sealed class Repository(WorkflowDocumentSource source) : IWorkflowDocumentRepository
    {
        public Task<WorkflowDocumentSource?> GetDocumentSourceAsync(Guid workflowId, CancellationToken cancellationToken) =>
            Task.FromResult<WorkflowDocumentSource?>(source);
        public Task<Endpoint?> GetActiveEndpointAsync(Guid? endpointId, string? endpointName, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Inventory context targets must not be resolved at dispatch time.");
    }
}
