using System.Text.Json;
using LiBot.Application.Models;

namespace LiBot.Application.Workflow;

public static class GuidanceWireDocument
{
    public static bool IsGuidance(string? code) => code is "SEARCH_AND_GUIDE_TO_BOOK" or "SEARCH_AND_GUIDE_TO_FACILITY";

    public static RobotWorkflowDocument Prepare(
        RobotWorkflowDocument source,
        double x,
        double y,
        double theta,
        Guid? endpointId = null,
        string? endpointName = null,
        string? arrivalNotifyText = null,
        string startNotifyText = "Mời bạn đi theo tôi.",
        double startWaitSec = 2.0,
        double arrivalWaitSec = 4.0)
    {
        if (!IsGuidance(source.Type) || !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(theta))
            throw new InvalidOperationException("A valid guidance destination is required.");

        var book = source.Type == "SEARCH_AND_GUIDE_TO_BOOK";
        var target = new GuidanceTargetEndpoint(
            endpointId ?? Guid.Empty,
            string.IsNullOrWhiteSpace(endpointName) ? (book ? "Kệ sách" : "Khu vực") : endpointName.Trim(),
            x,
            y,
            theta);

        var arrivalText = string.IsNullOrWhiteSpace(arrivalNotifyText)
            ? (book ? "Đã đến vị trí sách cần tìm." : $"Đã đến {target.Name}.")
            : arrivalNotifyText.Trim();

        var builtSteps = WorkflowPlanBuilder.BuildGuidancePlan(
            target,
            arrivalText,
            startNotifyText: startNotifyText,
            startWaitSec: startWaitSec,
            arrivalWaitSec: arrivalWaitSec,
            successMessage: book ? "Đã dẫn đến vị trí sách." : "Đã dẫn đến khu vực.",
            failureMessage: book ? "Không hoàn thành dẫn đường đến sách." : "Không hoàn thành dẫn đường đến khu vực.");

        var tasks = builtSteps.Select(step => new RobotWorkflowTaskDocument(
            Guid.NewGuid(),
            step.Sequence,
            step.Name,
            null,
            [new RobotWorkflowStepDocument(
                Guid.NewGuid(),
                step.Sequence,
                step.Type,
                JsonSerializer.SerializeToElement(step.ToRobotEnvelope()))])).ToArray();

        return source with { Tasks = tasks };
    }
}
