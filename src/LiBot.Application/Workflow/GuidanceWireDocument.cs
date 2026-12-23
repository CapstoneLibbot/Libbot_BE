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
        string? startNotifyText = null,
        double? startWaitSec = null,
        double? arrivalWaitSec = null,
        double? maxSpeed = null,
        string? bookTitle = null,
        string? shelfName = null,
        int? levelNumber = null)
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

        var resolvedStartNotify = !string.IsNullOrWhiteSpace(startNotifyText)
            ? startNotifyText.Trim()
            : ReadTemplateNotify(source, 1) ?? "Mời bạn đi theo tôi.";
        var resolvedStartWait = startWaitSec ?? ReadTemplateWaitSec(source, 2) ?? 2.0;
        var resolvedMaxSpeed = maxSpeed ?? ReadTemplateMaxSpeed(source, 3);
        var resolvedArrivalWait = arrivalWaitSec ?? ReadTemplateWaitSec(source, 5) ?? 4.0;
        var templateArrivalNotify = ReadTemplateNotify(source, 4);

        var arrivalText = !string.IsNullOrWhiteSpace(arrivalNotifyText)
            ? arrivalNotifyText.Trim()
            : !string.IsNullOrWhiteSpace(templateArrivalNotify) && !IsStaticDefaultArrivalMessage(templateArrivalNotify)
                ? FormatArrivalTemplate(templateArrivalNotify, bookTitle, shelfName ?? target.Name, levelNumber, target.Name)
                : (book
                    ? FormatArrivalTemplate("Đã đến vị trí sách {BookTitle}, sách nằm ở {ShelfName}, ngăn {LevelNumber}.", bookTitle, shelfName ?? target.Name, levelNumber, target.Name)
                    : $"Đã đến {target.Name}.");

        var builtSteps = WorkflowPlanBuilder.BuildGuidancePlan(
            target,
            arrivalText,
            startNotifyText: resolvedStartNotify,
            startWaitSec: resolvedStartWait,
            arrivalWaitSec: resolvedArrivalWait,
            maxSpeed: resolvedMaxSpeed,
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

    public static bool IsStaticDefaultArrivalMessage(string? content)
    {
        var trimmed = content?.Trim();
        return string.Equals(trimmed, "Đã đến vị trí sách cần tìm.", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Đã đến khu vực cần tìm.", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatArrivalTemplate(
        string template,
        string? bookTitle = null,
        string? shelfName = null,
        int? levelNumber = null,
        string? facilityName = null)
    {
        var result = template.Trim();
        if (!string.IsNullOrWhiteSpace(bookTitle))
            result = result.Replace("{BookTitle}", bookTitle.Trim(), StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(shelfName))
            result = result.Replace("{ShelfName}", shelfName.Trim(), StringComparison.OrdinalIgnoreCase);
        if (levelNumber is > 0)
            result = result.Replace("{LevelNumber}", levelNumber.Value.ToString(), StringComparison.OrdinalIgnoreCase);
        else
            result = result.Replace(", ngăn {LevelNumber}", "", StringComparison.OrdinalIgnoreCase)
                           .Replace("ngăn {LevelNumber}", "", StringComparison.OrdinalIgnoreCase)
                           .Replace("{LevelNumber}", "", StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(facilityName))
            result = result.Replace("{FacilityName}", facilityName.Trim(), StringComparison.OrdinalIgnoreCase);

        return result
            .Replace("vị trí sách {BookTitle}", "vị trí sách", StringComparison.OrdinalIgnoreCase)
            .Replace("{BookTitle}", "", StringComparison.OrdinalIgnoreCase)
            .Replace("{ShelfName}", "", StringComparison.OrdinalIgnoreCase)
            .Replace("{FacilityName}", "điểm đến", StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    private static JsonElement? FindStepParams(RobotWorkflowDocument source, int sequence, string stepType)
    {
        var step = source.Tasks?
            .SelectMany(t => t.Steps ?? [])
            .FirstOrDefault(s => s.Sequence == sequence && s.Type.Equals(stepType, StringComparison.OrdinalIgnoreCase));
        if (step?.Configuration is not { ValueKind: JsonValueKind.Object } cfg)
            return null;
        return cfg.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object ? p : cfg;
    }

    private static string? ReadTemplateNotify(RobotWorkflowDocument source, int sequence)
    {
        if (FindStepParams(source, sequence, "NOTIFY") is not { } p) return null;
        return p.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
    }

    private static double? ReadTemplateWaitSec(RobotWorkflowDocument source, int sequence)
    {
        if (FindStepParams(source, sequence, "WAIT") is not { } p) return null;
        return p.TryGetProperty("duration_sec", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetDouble(out var sec) ? sec : null;
    }

    private static double? ReadTemplateMaxSpeed(RobotWorkflowDocument source, int sequence)
    {
        if (FindStepParams(source, sequence, "MOVE") is not { } p) return null;
        return p.TryGetProperty("max_speed", out var m) && m.ValueKind == JsonValueKind.Number && m.TryGetDouble(out var spd) ? spd : null;
    }
}
