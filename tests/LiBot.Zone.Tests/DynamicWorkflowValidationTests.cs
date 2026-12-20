using System.Text.Json;
using LiBot.Application.Models;
using LiBot.Application.Services;
using LiBot.Application.Workflow;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class DynamicWorkflowValidationTests
{
    [Fact]
    public void DynamicWorkflowAcceptsMoveFollowedByEnd()
    {
        var service = new WorkflowDocumentService(null!);
        var tasks = new[]
        {
            new WorkflowTaskWriteRequest(1, "Move", null,
                [Step(1, "MOVE", "Move", new { target = "${target}", speed_mode = "NORMAL" }, 2)]),
            new WorkflowTaskWriteRequest(2, "End", null,
                [new WorkflowStepWriteRequest(2, "END", "End", JsonSerializer.SerializeToElement(new
                {
                    sequence = 2, type = "END", @params = new { result_status = "SUCCEEDED", message = "Done" },
                    output_mapping = new { }, transitions = new { }, policy = new { }
                }))])
        };

        Assert.Null(service.ValidateTasksForWorkflowType("GENERAL", tasks));
    }

    [Fact]
    public void DynamicWorkflowAcceptsTheMoveWaitNotifyEnvelopeFromTheFrontend()
    {
        var service = new WorkflowDocumentService(null!);
        var tasks = new[]
        {
            new WorkflowTaskWriteRequest(1, "Di chuyển tới điểm", null,
            [Step(1, "MOVE", "Di chuyển tới điểm", new { target = "${target}", speed_mode = "NORMAL" }, 2)]),
            new WorkflowTaskWriteRequest(2, "Chờ theo thời gian", null,
            [Step(2, "WAIT", "Chờ theo thời gian", new { time = 3 }, 3)]),
            new WorkflowTaskWriteRequest(3, "Phát thông báo", null,
            [Step(3, "NOTIFY", "Phát thông báo", new { channel = "SPEAKER_TTS", content = "Thông báo từ LiBot." }, 4)])
        };

        var error = service.ValidateTasksForWorkflowType("GENERAL", tasks);

        Assert.Null(error);
    }

    [Fact]
    public void DynamicWorkflowRejectsATypeOutsideAllowedSteps()
    {
        var service = new WorkflowDocumentService(null!);
        var tasks = new[]
        {
            new WorkflowTaskWriteRequest(1, "Kết thúc", null,
            [Step(1, "CAPTURE_IMAGE", "Chụp ảnh", new { }, 2)])
        };

        var error = service.ValidateTasksForWorkflowType("GENERAL", tasks);

        Assert.Contains("not allowed", error);
    }

    [Fact]
    public void DynamicWorkflowValidatesRuntimeAndFixedMoveModes()
    {
        var service = new WorkflowDocumentService(null!);
        var runtimeTasks = new[]
        {
            new WorkflowTaskWriteRequest(1, "Move", null,
                [Step(1, "MOVE", "Move", new { target_mode = "RUNTIME", target = (object?)null }, 2)]),
            new WorkflowTaskWriteRequest(2, "Wait", null,
                [Step(2, "WAIT", "Wait", new { duration_sec = 10 }, 3)]),
            new WorkflowTaskWriteRequest(3, "Notify", null,
                [Step(3, "NOTIFY", "Notify", new { channel = "SYSTEM", content = "Done" }, 4)]),
        };
        Assert.Null(service.ValidateTasksForWorkflowType("GENERAL", runtimeTasks));

        var badWait = new[]
        {
            new WorkflowTaskWriteRequest(1, "Wait", null,
                [Step(1, "WAIT", "Wait", new { duration_sec = 4000 }, 2)]),
        };
        Assert.Contains("3600", service.ValidateTasksForWorkflowType("GENERAL", badWait));
    }

    private static WorkflowStepWriteRequest Step(int sequence, string type, string name, object parameters, int nextSequence) =>
        new(sequence, type, name, JsonSerializer.SerializeToElement(new
        {
            sequence,
            type,
            @params = parameters,
            output_mapping = new { },
            transitions = new { on_success = nextSequence },
            policy = new { }
        }));
}
