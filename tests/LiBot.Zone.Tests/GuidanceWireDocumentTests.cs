using System.Text.Json;
using LiBot.Application.Models;
using LiBot.Application.Workflow;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public class GuidanceWireDocumentTests
{
    [Theory]
    [InlineData("SEARCH_AND_GUIDE_TO_BOOK", "Đã đến vị trí sách cần tìm.", "Không hoàn thành dẫn đường đến sách.")]
    [InlineData("SEARCH_AND_GUIDE_TO_FACILITY", "Đã đến khu vực cần tìm.", "Không hoàn thành dẫn đường đến khu vực.")]
    public void ProducesFourSequenceOnlySteps(string type, string announcement, string failure)
    {
        var tasks = new[] { "MOVE", "NOTIFY", "END", "END" }.Select((stepType, index) =>
            new RobotWorkflowTaskDocument(Guid.NewGuid(), index + 1, stepType, null,
                [new RobotWorkflowStepDocument(Guid.NewGuid(), index + 1, stepType,
                    JsonSerializer.SerializeToElement(new { id = $"old{index}" }))])).ToArray();
        var source = new RobotWorkflowDocument(1, Guid.NewGuid(), "Guidance", type, "real", tasks);
        var steps = GuidanceWireDocument.Prepare(source, 1.5, 2, 0).Steps;
        Assert.Equal(new[] { "1", "2", "3", "4" }, steps.Select(step => step.GetProperty("sequence").GetString()));
        Assert.All(steps, step => { Assert.False(step.TryGetProperty("id", out _)); Assert.False(step.TryGetProperty("name", out _)); });
        Assert.Equal(1.5, steps[0].GetProperty("params").GetProperty("target").GetProperty("x").GetDouble());
        Assert.Equal("4", steps[0].GetProperty("transitions").GetProperty("on_error").GetString());
        Assert.Equal(announcement, steps[1].GetProperty("params").GetProperty("content").GetString());
        Assert.Equal(failure, steps[3].GetProperty("params").GetProperty("message").GetString());
        var request = JsonSerializer.SerializeToElement(new GuidanceStartRequest("start_workflow", "job-id", "http://backend:5205", steps));
        Assert.Equal("http://backend:5205", request.GetProperty("backend_base_url").GetString());
        Assert.Equal(new[] { "backend_base_url", "command", "job_id", "steps" },
            request.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
    }
}
