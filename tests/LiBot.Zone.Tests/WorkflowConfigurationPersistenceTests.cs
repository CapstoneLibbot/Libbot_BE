using System.Text.Json;
using System.Text.Json.Nodes;
using LiBot.Application.Models;
using LiBot.Application.Interfaces;
using LiBot.Application.Services;
using LiBot.Application.Services.Workflow;
using LiBot.Domain.Enums;
using LiBot.Domain.Workflow;
using LiBot.Infrastructure.Persistence;
using LiBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class WorkflowConfigurationPersistenceTests
{
    [Fact]
    public async Task SystemWorkflowUpdateKeepsCodeAndSequenceBasedConfiguration()
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var db = new LiBotDbContext(options);
        var repository = new WorkflowRepository(db);
        var workflow = new WorkflowDefinition("Guide", null);
        workflow.SetType("SYSTEM"); workflow.SetCode("SEARCH_AND_GUIDE_TO_FACILITY"); workflow.SetActive(true);
        var move = JsonSerializer.Deserialize<JsonElement>("""
            {"sequence":"1","type":"MOVE","params":{"target":{"x":1.5,"y":2,"theta":0}},"output_mapping":{"move_status":"move_status"},"transitions":{"on_success":"2","on_error":"2"},"policy":{}}
            """);
        var end = JsonSerializer.Deserialize<JsonElement>("""
            {"sequence":"2","type":"END","name":"Done","params":{"result_status":"SUCCEEDED"},"output_mapping":{},"transitions":{},"policy":{}}
            """);
        var steps = new[] { new WorkflowStepWriteRequest(1, "MOVE", "Move", move), new WorkflowStepWriteRequest(2, "END", "Done", end) };
        await repository.CreateAsync(workflow, [new(1, "Move", null, [steps[0]]), new(2, "Done", null, [steps[1]])], default);
        var service = new WorkflowManagementService(repository, new WorkflowDocumentService(Mock.Of<IWorkflowDocumentRepository>()));
        var response = await service.UpdateAsync(workflow.Id,
            new WorkflowWriteRequest("Guide updated", null, "SYSTEM", "SEARCH_AND_GUIDE_TO_FACILITY", WorkflowStatus.Active, steps), default);
        Assert.NotNull(response.Value);
        Assert.Equal("SEARCH_AND_GUIDE_TO_FACILITY", response.Value!.Code);
        db.ChangeTracker.Clear();
        var saved = await db.TaskSteps.OrderBy(item => item.SequenceNo).ToListAsync();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(move.GetRawText()), JsonNode.Parse(saved[0].Configuration)));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(end.GetRawText()), JsonNode.Parse(saved[1].Configuration)));
    }

    [Fact]
    public async Task CreateAndUpdatePreserveSequenceEnvelopesWithoutAddingIdOrName()
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var db = new LiBotDbContext(options);
        var repository = new WorkflowRepository(db);
        var workflow = new WorkflowDefinition("Inventory", null);
        workflow.SetType("SYSTEM");
        workflow.SetCode("BOOKSHELF_INVENTORY");
        const string original = """
            {"sequence":"1","type":"PROCESS_DATA","params":{"action":"ADVANCE_INVENTORY_SCOPE","payload":{"shelves":[]}},"output_mapping":{"data.selected_shelf":"selected_shelf","data.has_next":"has_next"},"transitions":{"on_success":"2","on_error":"7"},"policy":{}}
            """;
        var step = new WorkflowStepWriteRequest(1, "PROCESS_DATA", "Select", JsonSerializer.Deserialize<JsonElement>(original));
        var tasks = new[] { new WorkflowTaskWriteRequest(1, "Select", null, [step]) };
        await repository.CreateAsync(workflow, tasks, default);
        var stored = await db.TaskSteps.SingleAsync();
        var originalId = stored.Id;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(original), JsonNode.Parse(stored.Configuration)));

        var changed = JsonNode.Parse(original)!.AsObject();
        changed["name"] = "Specified in JSON";
        changed["params"]!["payload"]!["shelves"] = new JsonArray("example");
        var updatedStep = step with { Configuration = JsonSerializer.SerializeToElement(changed) };
        await repository.UpdateAsync(workflow, [new WorkflowTaskWriteRequest(1, "Select", null, [updatedStep])], default);
        db.ChangeTracker.Clear();
        stored = await db.TaskSteps.SingleAsync();
        Assert.Equal(originalId, stored.Id);
        Assert.True(JsonNode.DeepEquals(changed, JsonNode.Parse(stored.Configuration)));
        Assert.False(JsonDocument.Parse(stored.Configuration).RootElement.TryGetProperty("id", out _));
    }
}
