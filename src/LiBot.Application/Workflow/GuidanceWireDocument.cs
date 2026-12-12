using System.Text.Json;
using LiBot.Application.Models;

namespace LiBot.Application.Workflow;

public static class GuidanceWireDocument
{
    public static bool IsGuidance(string? code) => code is "SEARCH_AND_GUIDE_TO_BOOK" or "SEARCH_AND_GUIDE_TO_FACILITY";

    public static RobotWorkflowDocument Prepare(RobotWorkflowDocument source, double x, double y, double theta)
    {
        if (!IsGuidance(source.Type) || !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(theta))
            throw new InvalidOperationException("A valid guidance destination is required.");
        var candidates = source.Tasks.OrderBy(task => task.Sequence).SelectMany(task => task.Steps.OrderBy(step => step.Sequence)).ToArray();
        var move = candidates.FirstOrDefault(step => step.Type.Equals("MOVE", StringComparison.OrdinalIgnoreCase));
        var notify = candidates.FirstOrDefault(step => step.Type.Equals("NOTIFY", StringComparison.OrdinalIgnoreCase));
        var endings = candidates.Where(step => step.Type.Equals("END", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (move is null || notify is null || endings.Length != 2)
            throw new InvalidOperationException("A guidance workflow must have MOVE, NOTIFY and two END steps.");
        var original = new[] { move, notify, endings[0], endings[1] };
        var book = source.Type == "SEARCH_AND_GUIDE_TO_BOOK";
        var definitions = new object[]
        {
            new { sequence = "1", type = "MOVE", @params = new { target = new { x, y, theta } }, output_mapping = new { move_status = "move_status", final_pose = "current_pose" }, transitions = new { on_success = "2", on_error = "4" }, policy = new { } },
            new { sequence = "2", type = "NOTIFY", @params = new { channel = "SPEAKER_TTS", content = book ? "Đã đến vị trí sách cần tìm." : "Đã đến khu vực cần tìm." }, output_mapping = new { }, transitions = new { on_success = "3", on_error = "4" }, policy = new { } },
            new { sequence = "3", type = "END", @params = new { result_status = "SUCCEEDED", message = book ? "Đã dẫn đến vị trí sách." : "Đã dẫn đến khu vực." }, output_mapping = new { }, transitions = new { }, policy = new { } },
            new { sequence = "4", type = "END", @params = new { result_status = "FAILED", message = book ? "Không hoàn thành dẫn đường đến sách." : "Không hoàn thành dẫn đường đến khu vực." }, output_mapping = new { }, transitions = new { }, policy = new { } }
        };
        var tasks = original.Select((step, index) => new RobotWorkflowTaskDocument(step.TaskStepId, index + 1,
            (index + 1).ToString(), null,
            [new RobotWorkflowStepDocument(step.TaskStepId, index + 1, step.Type, JsonSerializer.SerializeToElement(definitions[index]))])).ToArray();
        return source with { Tasks = tasks };
    }
}
