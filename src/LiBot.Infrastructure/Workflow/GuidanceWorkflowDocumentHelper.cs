using System.Text.Json;
using LiBot.Application.Models;

namespace LiBot.Infrastructure.Workflow;

/// <summary>
/// Builds job-scoped guidance workflow documents with pre-resolved navigation coordinates
/// and TTS notification content without mutating shared workflow templates.
/// </summary>
internal static class GuidanceWorkflowDocumentHelper
{
    public static RobotWorkflowDocument CreatePreparedDocument(
        RobotWorkflowDocument sourceDocument,
        double x,
        double y,
        double theta,
        string moveStepName,
        string notifyStepName,
        string notifyContent,
        string successMessage,
        string failureMessage)
    {
        var primaryTask = sourceDocument.Tasks.OrderBy(item => item.Sequence).FirstOrDefault()
            ?? throw new InvalidOperationException("Guidance workflow must contain at least one task.");

        var existingStepIds = sourceDocument.Tasks
            .OrderBy(task => task.Sequence)
            .SelectMany(task => task.Steps.OrderBy(step => step.Sequence))
            .Select(step => step.TaskStepId)
            .Where(id => id != Guid.Empty)
            .ToList();
        if (existingStepIds.Count == 0)
            throw new InvalidOperationException("Guidance workflow must contain at least one task step.");

        Guid StepIdAt(int index) => existingStepIds[index < existingStepIds.Count ? index : 0];

        var steps = new[]
        {
            CreateStep(
                taskStepId: StepIdAt(0),
                sequence: 1,
                id: "S1",
                type: "MOVE",
                name: moveStepName,
                parameters: new
                {
                    target = new { x, y, theta },
                    speed_mode = "SLOW_GUIDE",
                    obstacle_policy = "WAIT_RESUME",
                    timeout_sec = 180
                },
                transitions: new { on_success = "S2", on_error = "S90", on_timeout = "S90" }),
            CreateStep(
                taskStepId: StepIdAt(1),
                sequence: 2,
                id: "S2",
                type: "NOTIFY",
                name: notifyStepName,
                parameters: new
                {
                    channel = "SPEAKER_TTS",
                    message_type = "INFO",
                    content = notifyContent
                },
                transitions: new { on_success = "S3", on_error = "S90" }),
            CreateStep(
                taskStepId: StepIdAt(2),
                sequence: 3,
                id: "S3",
                type: "END",
                name: "Kết thúc thành công",
                parameters: new { result_status = "SUCCEEDED", message = successMessage },
                transitions: new { }),
            CreateStep(
                taskStepId: StepIdAt(3),
                sequence: 4,
                id: "S90",
                type: "END",
                name: "Kết thúc thất bại",
                parameters: new { result_status = "FAILED", message = failureMessage },
                transitions: new { })
        };

        var tasks = new[]
        {
            new RobotWorkflowTaskDocument(
                primaryTask.WorkflowTaskId,
                Sequence: primaryTask.Sequence,
                Name: primaryTask.Name,
                Description: primaryTask.Description,
                Steps: steps)
        };

        return sourceDocument with { Tasks = tasks };
    }

    private static RobotWorkflowStepDocument CreateStep(
        Guid taskStepId,
        int sequence,
        string id,
        string type,
        string name,
        object parameters,
        object transitions)
    {
        var configuration = JsonSerializer.SerializeToElement(new
        {
            id,
            type,
            name,
            @params = parameters,
            output_mapping = new { },
            transitions,
            policy = new { }
        });

        return new RobotWorkflowStepDocument(taskStepId, sequence, type, configuration);
    }
}
