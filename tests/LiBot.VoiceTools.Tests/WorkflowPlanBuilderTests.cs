using System.Text.Json;
using LiBot.Application.Models;
using LiBot.Application.Workflow;
using Xunit;

namespace LiBot.VoiceTools.Tests;

public sealed class WorkflowPlanBuilderTests
{
    [Fact]
    public void SelectNearestEndpoint_PicksCloserEndpointToRobotPose()
    {
        var start = new GuidanceTargetEndpoint(Guid.NewGuid(), "Start", 1.0, 1.0, 0.0);
        var end = new GuidanceTargetEndpoint(Guid.NewGuid(), "End", 10.0, 1.0, 0.0);

        var chosen = WorkflowPlanBuilder.SelectNearestEndpoint(start, end, robotX: 9.2, robotY: 1.5);
        Assert.Equal(end.EndpointId, chosen.EndpointId);
    }

    [Fact]
    public void BuildGuidancePlan_ProducesSixStepSequenceWithoutLegacyEnums()
    {
        var target = new GuidanceTargetEndpoint(Guid.NewGuid(), "Kệ A", 2.0, 3.0, 0.5);
        var steps = WorkflowPlanBuilder.BuildGuidancePlan(target, "Đã đến vị trí sách Clean Code.", startWaitSec: 2, arrivalWaitSec: 4);

        Assert.Equal(["NOTIFY", "WAIT", "MOVE", "NOTIFY", "WAIT", "END", "END"], steps.Select(s => s.Type).ToArray());
        Assert.False(steps[2].Params.ContainsKey("speed_mode"));
        Assert.False(steps[2].Params.ContainsKey("obstacle_policy"));
    }

    [Fact]
    public void BuildInventoryPlan_FlattensShelvesWithPerShelfFailureBranch()
    {
        var ep1 = new GuidanceTargetEndpoint(Guid.NewGuid(), "S1", 1, 1, 0);
        var ep2 = new GuidanceTargetEndpoint(Guid.NewGuid(), "E1", 1, 3, 0);
        var shelves = new[]
        {
            new InventoryShelfPlanInput(Guid.NewGuid(), "Kệ A1", ep1, ep2, ExpectedLevels: 3),
            new InventoryShelfPlanInput(Guid.NewGuid(), "Kệ A2", ep1, ep2, ExpectedLevels: 2)
        };

        var steps = WorkflowPlanBuilder.BuildInventoryPlan(shelves);
        Assert.Equal(9, steps.Count);
        Assert.Equal("SCAN", steps[1].Type);
        Assert.Equal(3, steps[1].Params["expected_levels"]);
        Assert.Equal("RECORD_SHELF_FAILURE", steps[3].Params["action"]);
        Assert.Equal("5", steps[2].Transitions!["on_success"]);
        Assert.Equal("END", steps[8].Type);
    }

    [Fact]
    public void BuildPatrolPlan_FlattensPointsWithPerPointFailureBranch()
    {
        var points = new[]
        {
            new PatrolPointPlanInput(Guid.NewGuid(), "Điểm 1", 1, 2, 0),
            new PatrolPointPlanInput(Guid.NewGuid(), "Điểm 2", 4, 5, 1.57)
        };

        var steps = WorkflowPlanBuilder.BuildPatrolPlan(points);
        Assert.Equal(7, steps.Count);
        Assert.Equal("CAPTURE_IMAGE", steps[1].Type);
        Assert.Equal("RECORD_PATROL_FAILURE", steps[2].Params["action"]);
        Assert.Equal("4", steps[1].Transitions!["on_success"]);
        Assert.Equal("END", steps[6].Type);
    }

    [Fact]
    public void BuildGeneralPlan_AppliesOverridesAndFallsBackToDefaults()
    {
        var defs = new[]
        {
            new GeneralStepDefinition(1, "MOVE", "Go", JsonSerializer.SerializeToElement(new { })),
            new GeneralStepDefinition(2, "WAIT", "Pause", JsonSerializer.SerializeToElement(new { duration_sec = 5 })),
            new GeneralStepDefinition(3, "NOTIFY", "Say", JsonSerializer.SerializeToElement(new { channel = "SPEAKER_TTS", content = "Default" })),
        };
        var overrides = new[]
        {
            new GeneralStepOverride(1, Target: new GuidanceTargetEndpoint(Guid.NewGuid(), "Sảnh", 1, 2, 0)),
            new GeneralStepOverride(3, Content: "Custom Override")
        };

        var steps = WorkflowPlanBuilder.BuildGeneralPlan(defs, overrides);
        Assert.Equal(5, steps.Count);
        Assert.Equal(5.0, steps[1].Params["duration_sec"]);
        Assert.Equal("Custom Override", steps[2].Params["content"]);
        Assert.Equal("SUCCEEDED", steps[3].Params["result_status"]);
    }

    [Fact]
    public void ObjectStorageKey_FormatsReadablePatrolKey()
    {
        var jobId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var evId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var key = ObjectStorageKey.PatrolEndpointImage(jobId, 1, "Khu đọc sách A", evId, new DateTimeOffset(2026, 12, 23, 1, 0, 0, TimeSpan.Zero));

        Assert.Equal("patrol/2026-12-23/job-11111111-2222-3333-4444-555555555555/01-khu-doc-sach-a_aaaaaaaabbbbccccddddeeeeeeeeeeee.jpg", key);
    }
}
