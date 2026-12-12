using LiBot.Application.Models;
using LiBot.Application.Services;
using LiBot.Application.Services.Workflow;
using LiBot.Application.Workflow;
using Moq;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class PatrolChargingTemplateTests
{
    [Theory]
    [InlineData("LIBRARY_PATROL", 6)]
    [InlineData("ROBOT_RETURN_AND_CHARGING", 4)]
    public void NewWorkflowTemplatesValidateAndUseSequence(string code, int count)
    {
        var template = WorkflowTemplates.All.Single(item => item.Code == code);
        Assert.Equal(count, template.Steps.Count);
        var steps = template.Steps.Select(step => new WorkflowStepWriteRequest(step.Sequence, step.Type, step.Name, step.Configuration)).ToArray();
        Assert.Null(new WorkflowDocumentService(Mock.Of<IWorkflowDocumentRepository>()).ValidateSteps(steps));
        Assert.All(template.Steps, step => {
            Assert.Equal(step.Sequence.ToString(), step.Configuration.GetProperty("sequence").GetString());
            Assert.False(step.Configuration.TryGetProperty("id", out _));
        });
    }

    [Fact]
    public void PatrolStartsWithLocalEndpointSelectionAndChargingHasRequestedTarget()
    {
        var patrol = WorkflowTemplates.All.Single(item => item.Code == "LIBRARY_PATROL");
        Assert.Equal("ADVANCE_PATROL_ENDPOINT", patrol.Steps[0].Configuration.GetProperty("params").GetProperty("action").GetString());
        Assert.Equal("CAPTURE_IMAGE", patrol.Steps[3].Type);
        var charging = WorkflowTemplates.All.Single(item => item.Code == "ROBOT_RETURN_AND_CHARGING");
        var target = charging.Steps[0].Configuration.GetProperty("params").GetProperty("target");
        Assert.Equal(2.0, target.GetProperty("x").GetDouble());
        Assert.Equal(3.0, target.GetProperty("y").GetDouble());
        Assert.Contains("\u0111i\u1ec3m s\u1ea1c", charging.Steps[1].Configuration.GetProperty("params").GetProperty("content").GetString());
    }
}
