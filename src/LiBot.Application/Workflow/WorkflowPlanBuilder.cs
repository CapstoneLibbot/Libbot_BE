using System.Text.Json;

namespace LiBot.Application.Workflow;

public sealed record GuidanceTargetEndpoint(
    Guid EndpointId,
    string Name,
    double X,
    double Y,
    double Theta);

public sealed record InventoryShelfPlanInput(
    Guid ShelfId,
    string ShelfCode,
    GuidanceTargetEndpoint StartEndpoint,
    GuidanceTargetEndpoint EndEndpoint,
    int ExpectedLevels,
    double ShelfClearanceM = 0.75,
    double BookDetectConfThreshold = 0.50,
    double? MaxSpeed = null);

public sealed record PatrolPointPlanInput(
    Guid EndpointId,
    string EndpointName,
    double X,
    double Y,
    double Theta,
    double? MaxSpeed = null);

public sealed record GeneralStepDefinition(
    int Sequence,
    string StepType,
    string Name,
    JsonElement Configuration);

public sealed record GeneralStepOverride(
    int Sequence,
    GuidanceTargetEndpoint? Target = null,
    double? MaxSpeed = null,
    double? DurationSec = null,
    string? Channel = null,
    string? Content = null);

public sealed record BuiltWorkflowStep(
    int Sequence,
    string Id,
    string Type,
    string Name,
    Dictionary<string, object?> Params,
    Dictionary<string, string>? Outputs = null,
    Dictionary<string, string>? Transitions = null)
{
    public Dictionary<string, object?> ToRobotEnvelope()
    {
        var envelope = new Dictionary<string, object?>
        {
            ["id"] = Id,
            ["sequence"] = Sequence.ToString(),
            ["type"] = Type,
            ["name"] = Name,
            ["params"] = Params,
            ["output_mapping"] = Outputs ?? new Dictionary<string, string>(),
            ["transitions"] = Transitions ?? new Dictionary<string, string>(),
            ["policy"] = new Dictionary<string, object?>()
        };
        if (Outputs is { Count: > 0 })
            envelope["outputs"] = Outputs;
        return envelope;
    }
}

/// <summary>
/// Typed C# plan builder for all 5 SYSTEM workflows and linear GENERAL workflows,
/// replacing legacy JSON placeholder templates and robot-side loop expansion.
/// </summary>
public static class WorkflowPlanBuilder
{
    public static GuidanceTargetEndpoint SelectNearestEndpoint(
        GuidanceTargetEndpoint? start,
        GuidanceTargetEndpoint? end,
        double? robotX,
        double? robotY)
    {
        if (start is null && end is null)
            throw new InvalidOperationException("At least one shelf or facility endpoint is required.");
        if (start is null) return end!;
        if (end is null || start.EndpointId == end.EndpointId) return start;
        if (!robotX.HasValue || !robotY.HasValue || !double.IsFinite(robotX.Value) || !double.IsFinite(robotY.Value))
            return start;

        var startDistSq = Math.Pow(start.X - robotX.Value, 2) + Math.Pow(start.Y - robotY.Value, 2);
        var endDistSq = Math.Pow(end.X - robotX.Value, 2) + Math.Pow(end.Y - robotY.Value, 2);
        return endDistSq < startDistSq ? end : start;
    }

    public static IReadOnlyList<BuiltWorkflowStep> BuildGuidancePlan(
        GuidanceTargetEndpoint target,
        string arrivalNotifyText,
        string startNotifyText = "Mời bạn đi theo tôi.",
        double startWaitSec = 2.0,
        double arrivalWaitSec = 4.0,
        double? maxSpeed = null,
        string successMessage = "Đã hoàn thành dẫn đường.",
        string failureMessage = "Không hoàn thành dẫn đường.")
    {
        const string failId = "7";
        var moveParams = BuildMoveParams(target, maxSpeed);

        return
        [
            new(1, "1", "NOTIFY", "Thông báo bắt đầu dẫn đường",
                new() { ["channel"] = "SPEAKER_TTS", ["content"] = startNotifyText },
                null,
                new() { ["on_success"] = "2", ["on_error"] = failId }),
            new(2, "2", "WAIT", "Chờ đọc thông báo bắt đầu",
                new() { ["duration_sec"] = Math.Max(0, startWaitSec) },
                null,
                new() { ["on_success"] = "3", ["on_error"] = failId }),
            new(3, "3", "MOVE", "Di chuyển đến điểm đích",
                moveParams,
                new() { ["move_status"] = "move_status", ["final_pose"] = "current_pose" },
                new() { ["on_success"] = "4", ["on_error"] = failId, ["on_timeout"] = failId }),
            new(4, "4", "NOTIFY", "Thông báo đã đến nơi",
                new() { ["channel"] = "SPEAKER_TTS", ["content"] = arrivalNotifyText },
                null,
                new() { ["on_success"] = "5", ["on_error"] = failId }),
            new(5, "5", "WAIT", "Chờ đọc thông báo tới nơi",
                new() { ["duration_sec"] = Math.Max(0, arrivalWaitSec) },
                null,
                new() { ["on_success"] = "6", ["on_error"] = failId }),
            new(6, "6", "END", "Kết thúc thành công",
                new() { ["result_status"] = "SUCCEEDED", ["message"] = successMessage }),
            new(7, failId, "END", "Kết thúc thất bại",
                new() { ["result_status"] = "FAILED", ["message"] = failureMessage })
        ];
    }

    public static IReadOnlyList<BuiltWorkflowStep> BuildInventoryPlan(IReadOnlyList<InventoryShelfPlanInput> shelves)
    {
        if (shelves.Count == 0)
            throw new ArgumentException("At least one shelf is required for inventory.", nameof(shelves));

        var steps = new List<BuiltWorkflowStep>(shelves.Count * 4 + 1);
        var endId = (shelves.Count * 4 + 1).ToString();

        for (var i = 0; i < shelves.Count; i++)
        {
            var shelf = shelves[i];
            var baseSeq = i * 4;
            var moveId = (baseSeq + 1).ToString();
            var scanId = (baseSeq + 2).ToString();
            var verifyId = (baseSeq + 3).ToString();
            var failShelfId = (baseSeq + 4).ToString();
            var nextId = i + 1 < shelves.Count ? (baseSeq + 5).ToString() : endId;

            steps.Add(new(baseSeq + 1, moveId, "MOVE", $"Di chuyển tới kệ {shelf.ShelfCode}",
                BuildMoveParams(shelf.StartEndpoint, shelf.MaxSpeed),
                new() { ["move_status"] = "move_status", ["final_pose"] = "current_pose" },
                new() { ["on_success"] = scanId, ["on_error"] = failShelfId, ["on_timeout"] = failShelfId }));

            steps.Add(new(baseSeq + 2, scanId, "SCAN", $"Quét kệ {shelf.ShelfCode}",
                new()
                {
                    ["shelf_id"] = shelf.ShelfId.ToString("D"),
                    ["shelf_code"] = shelf.ShelfCode,
                    ["start_endpoint"] = EndpointPayload(shelf.StartEndpoint),
                    ["end_endpoint"] = EndpointPayload(shelf.EndEndpoint),
                    ["expected_levels"] = Math.Max(1, shelf.ExpectedLevels),
                    ["shelf_clearance_m"] = shelf.ShelfClearanceM,
                    ["book_detect_conf_threshold"] = shelf.BookDetectConfThreshold
                },
                new() { ["scanned_items"] = "scanned_items", ["missing_qr_books"] = "missing_qr_books" },
                new() { ["on_success"] = verifyId, ["on_error"] = failShelfId, ["on_timeout"] = failShelfId }));

            steps.Add(new(baseSeq + 3, verifyId, "PROCESS_DATA", $"Đối soát kệ {shelf.ShelfCode}",
                new()
                {
                    ["action"] = "VERIFY_BOOK",
                    ["payload"] = new Dictionary<string, object?>
                    {
                        ["shelf_id"] = shelf.ShelfId.ToString("D"),
                        ["scanned_items"] = "${scanned_items}",
                        ["missing_qr_books"] = "${missing_qr_books}"
                    }
                },
                null,
                new() { ["on_success"] = nextId, ["on_error"] = failShelfId }));

            steps.Add(new(baseSeq + 4, failShelfId, "PROCESS_DATA", $"Ghi nhận lỗi kệ {shelf.ShelfCode}",
                new()
                {
                    ["action"] = "RECORD_SHELF_FAILURE",
                    ["payload"] = new Dictionary<string, object?>
                    {
                        ["shelf_id"] = shelf.ShelfId.ToString("D"),
                        ["reason"] = "${last_error}"
                    }
                },
                null,
                new() { ["on_success"] = nextId, ["on_error"] = nextId }));
        }

        steps.Add(new(shelves.Count * 4 + 1, endId, "END", "Kết thúc kiểm kê",
            new() { ["result_status"] = "SUCCEEDED", ["message"] = "Kiểm kê hoàn tất." }));

        return steps;
    }

    public static IReadOnlyList<BuiltWorkflowStep> BuildPatrolPlan(IReadOnlyList<PatrolPointPlanInput> points)
    {
        if (points.Count == 0)
            throw new ArgumentException("At least one endpoint is required for patrol.", nameof(points));

        var steps = new List<BuiltWorkflowStep>(points.Count * 3 + 1);
        var endId = (points.Count * 3 + 1).ToString();

        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            var baseSeq = i * 3;
            var moveId = (baseSeq + 1).ToString();
            var captureId = (baseSeq + 2).ToString();
            var failPointId = (baseSeq + 3).ToString();
            var nextId = i + 1 < points.Count ? (baseSeq + 4).ToString() : endId;

            var target = new GuidanceTargetEndpoint(point.EndpointId, point.EndpointName, point.X, point.Y, point.Theta);
            steps.Add(new(baseSeq + 1, moveId, "MOVE", $"Di chuyển tới {point.EndpointName}",
                BuildMoveParams(target, point.MaxSpeed),
                new() { ["move_status"] = "move_status", ["final_pose"] = "final_pose" },
                new() { ["on_success"] = captureId, ["on_error"] = failPointId, ["on_timeout"] = failPointId }));

            steps.Add(new(baseSeq + 2, captureId, "CAPTURE_IMAGE", $"Chụp ảnh {point.EndpointName}",
                new()
                {
                    ["sequence"] = i + 1,
                    ["endpoint_id"] = point.EndpointId.ToString("D"),
                    ["endpoint_name"] = point.EndpointName
                },
                null,
                new() { ["on_success"] = nextId, ["on_error"] = failPointId, ["on_timeout"] = failPointId }));

            steps.Add(new(baseSeq + 3, failPointId, "PROCESS_DATA", $"Ghi nhận lỗi điểm {point.EndpointName}",
                new()
                {
                    ["action"] = "RECORD_PATROL_FAILURE",
                    ["payload"] = new Dictionary<string, object?>
                    {
                        ["sequence"] = i + 1,
                        ["endpoint_id"] = point.EndpointId.ToString("D"),
                        ["reason"] = "${last_error}"
                    }
                },
                null,
                new() { ["on_success"] = nextId, ["on_error"] = nextId }));
        }

        steps.Add(new(points.Count * 3 + 1, endId, "END", "Kết thúc tuần tra",
            new() { ["result_status"] = "SUCCEEDED", ["message"] = "Robot đã hoàn thành tuyến tuần tra." }));

        return steps;
    }

    public static IReadOnlyList<BuiltWorkflowStep> BuildChargingPlan(
        GuidanceTargetEndpoint charger,
        double? maxSpeed = null)
    {
        const string failId = "4";
        return
        [
            new(1, "1", "MOVE", "Di chuyển đến điểm sạc",
                BuildMoveParams(charger, maxSpeed),
                new() { ["move_status"] = "move_status", ["final_pose"] = "final_pose" },
                new() { ["on_success"] = "2", ["on_error"] = failId, ["on_timeout"] = failId }),
            new(2, "2", "NOTIFY", "Thông báo kết nối sạc",
                new() { ["channel"] = "SPEAKER_TTS", ["content"] = "Robot đã đến điểm sạc. Vui lòng kết nối bộ sạc." },
                null,
                new() { ["on_success"] = "3", ["on_error"] = failId }),
            new(3, "3", "END", "Kết thúc thành công",
                new() { ["result_status"] = "SUCCEEDED", ["message"] = "Robot đã đến điểm sạc." }),
            new(4, failId, "END", "Kết thúc thất bại",
                new() { ["result_status"] = "FAILED", ["message"] = "Robot chưa hoàn tất nhiệm vụ về điểm sạc." })
        ];
    }

    public static IReadOnlyList<BuiltWorkflowStep> BuildGeneralPlan(
        IReadOnlyList<GeneralStepDefinition> templateSteps,
        IReadOnlyList<GeneralStepOverride>? overrides = null)
    {
        if (templateSteps.Count == 0)
            throw new ArgumentException("General workflow must have at least one step.", nameof(templateSteps));

        var ordered = templateSteps.OrderBy(s => s.Sequence).ToList();
        var overrideMap = (overrides ?? []).ToDictionary(o => o.Sequence);
        var hasEnd = ordered.Any(s => string.Equals(s.StepType, "END", StringComparison.OrdinalIgnoreCase));
        var totalSteps = hasEnd ? ordered.Count : ordered.Count + 1;
        var failId = (totalSteps + 1).ToString();

        var built = new List<BuiltWorkflowStep>(totalSteps + 1);
        for (var i = 0; i < ordered.Count; i++)
        {
            var step = ordered[i];
            var seq = i + 1;
            var id = seq.ToString();
            var nextId = (seq + 1).ToString();
            var stepType = step.StepType.Trim().ToUpperInvariant();
            overrideMap.TryGetValue(step.Sequence, out var stepOverride);
            var cfg = step.Configuration;

            switch (stepType)
            {
                case "MOVE":
                    var target = stepOverride?.Target
                        ?? throw new InvalidOperationException($"MOVE step {step.Sequence} requires a target endpoint.");
                    var maxSpeed = stepOverride.MaxSpeed ?? ReadOptionalDouble(cfg, "max_speed", "maxSpeed");
                    built.Add(new(seq, id, "MOVE", step.Name,
                        BuildMoveParams(target, maxSpeed),
                        new() { ["move_status"] = "move_status", ["final_pose"] = "current_pose" },
                        new() { ["on_success"] = nextId, ["on_error"] = failId, ["on_timeout"] = failId }));
                    break;

                case "WAIT":
                    var durationSec = stepOverride?.DurationSec
                        ?? ReadOptionalDouble(cfg, "duration_sec", "durationSec")
                        ?? 3.0;
                    built.Add(new(seq, id, "WAIT", step.Name,
                        new() { ["duration_sec"] = Math.Max(0, durationSec) },
                        null,
                        new() { ["on_success"] = nextId, ["on_error"] = failId }));
                    break;

                case "NOTIFY":
                    var channel = stepOverride?.Channel
                        ?? ReadOptionalString(cfg, "channel")
                        ?? "SPEAKER_TTS";
                    var content = stepOverride?.Content
                        ?? ReadOptionalString(cfg, "content")
                        ?? string.Empty;
                    built.Add(new(seq, id, "NOTIFY", step.Name,
                        new() { ["channel"] = channel, ["content"] = content },
                        null,
                        new() { ["on_success"] = nextId, ["on_error"] = failId }));
                    break;

                case "END":
                    var resultStatus = ReadOptionalString(cfg, "result_status", "resultStatus") ?? "SUCCEEDED";
                    var message = ReadOptionalString(cfg, "message") ?? "Đã hoàn tất nhiệm vụ.";
                    built.Add(new(seq, id, "END", step.Name,
                        new() { ["result_status"] = resultStatus, ["message"] = message }));
                    break;

                default:
                    throw new InvalidOperationException($"Step type '{step.StepType}' is not supported in GENERAL workflows.");
            }
        }

        if (!hasEnd)
        {
            built.Add(new(totalSteps, totalSteps.ToString(), "END", "Kết thúc thành công",
                new() { ["result_status"] = "SUCCEEDED", ["message"] = "Đã hoàn tất nhiệm vụ." }));
        }

        built.Add(new(totalSteps + 1, failId, "END", "Kết thúc thất bại",
            new() { ["result_status"] = "FAILED", ["message"] = "Nhiệm vụ chưa hoàn tất." }));

        return built;
    }

    private static Dictionary<string, object?> BuildMoveParams(GuidanceTargetEndpoint target, double? maxSpeed)
    {
        var p = new Dictionary<string, object?> { ["target"] = EndpointPayload(target) };
        if (maxSpeed.HasValue && double.IsFinite(maxSpeed.Value) && maxSpeed.Value > 0)
            p["max_speed"] = maxSpeed.Value;
        return p;
    }

    private static Dictionary<string, object?> EndpointPayload(GuidanceTargetEndpoint ep) => new()
    {
        ["endpoint_id"] = ep.EndpointId.ToString("D"),
        ["name"] = ep.Name,
        ["x"] = ep.X,
        ["y"] = ep.Y,
        ["theta"] = ep.Theta
    };

    private static double? ReadOptionalDouble(JsonElement el, params string[] names)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        if (el.TryGetProperty("params", out var nested) && nested.ValueKind == JsonValueKind.Object)
            el = nested;
        foreach (var name in names)
        {
            if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var v))
                return v;
        }
        return null;
    }

    private static string? ReadOptionalString(JsonElement el, params string[] names)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        if (el.TryGetProperty("params", out var nested) && nested.ValueKind == JsonValueKind.Object)
            el = nested;
        foreach (var name in names)
        {
            if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString();
        }
        return null;
    }
}
