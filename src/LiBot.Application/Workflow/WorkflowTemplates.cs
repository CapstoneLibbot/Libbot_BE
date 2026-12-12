using System.Text.Json;
using LiBot.Application.Models;

namespace LiBot.Application.Workflow;

public static class WorkflowTemplates
{
    private static JsonElement Config(object value) => JsonSerializer.SerializeToElement(value);

    private static WorkflowTemplateStep MakeStep(int sequence, string type, string name, Dictionary<string, object?> config)
    {
        config["sequence"] = sequence.ToString();
        return new WorkflowTemplateStep(sequence, type, name, Config(config));
    }

    private static WorkflowTemplateStep MakeEnvelopeStep(
        int sequence,
        string type,
        string name,
        Dictionary<string, object?> parameters,
        object? outputMapping,
        object transitions,
        object? policy = null)
    {
        var envelope = new Dictionary<string, object?>
        {
            ["sequence"] = sequence.ToString(),
            ["type"] = type,
            ["params"] = parameters,
            ["output_mapping"] = outputMapping ?? new Dictionary<string, string>(),
            ["transitions"] = transitions,
            ["policy"] = policy ?? new { max_attempts = 1 }
        };
        return new WorkflowTemplateStep(sequence, type, name, Config(envelope));
    }

    public static readonly IReadOnlyList<WorkflowTemplateResponse> All =
    [
        CreateReturnAndChargingTemplate(),
        new("search-guide-book", "Tìm và hướng dẫn tới sách", "Dẫn reader tới kệ của bản sách đã chọn và thông báo vị trí.", "SYSTEM", "SEARCH_AND_GUIDE_TO_BOOK", new[]
        {
            MakeEnvelopeStep(1, "MOVE", "Di chuyển đến kệ sách",
                new() { ["target"] = "${endpoint}" },
                new { move_status = "move_status", final_pose = "current_pose" },
                new { on_success = "2", on_error = "4" }, new { }),
            MakeEnvelopeStep(2, "NOTIFY", "Thông báo đã đến kệ sách",
                new() { ["channel"] = "SPEAKER_TTS", ["content"] = "Đã đến vị trí sách cần tìm." },
                null,
                new { on_success = "3", on_error = "4" }, new { }),
            MakeEnvelopeStep(3, "END", "Kết thúc thành công",
                new() { ["result_status"] = "SUCCEEDED", ["message"] = "Đã dẫn đến vị trí sách." },
                null,
                new { }, new { }),
            MakeEnvelopeStep(4, "END", "Kết thúc thất bại",
                new() { ["result_status"] = "FAILED", ["message"] = "Không hoàn thành dẫn đường đến sách." },
                null,
                new { }, new { })
        }),
        CreateFacilityGuidanceTemplate(),
        new("bookshelf-inventory", "Kiểm kê kệ sách", "Quét và đối soát các kệ đã chọn.", "SYSTEM", "BOOKSHELF_INVENTORY", new[]
        {
            MakeEnvelopeStep(1, "PROCESS_DATA", "ADVANCE_INVENTORY_SHELF",
                new() { ["action"] = "ADVANCE_INVENTORY_SCOPE", ["payload"] = new { shelves = Array.Empty<object>() } },
                new Dictionary<string, string> { ["data.selected_shelf"] = "selected_shelf", ["data.has_next"] = "has_next" },
                new { on_success = "2", on_error = "7" }, new { }),
            MakeEnvelopeStep(2, "EVALUATE", "CHECK_INVENTORY_SHELF",
                new() { ["left"] = "${has_next}", ["operator"] = "EQUAL", ["right"] = true }, null,
                new { on_true = "3", on_false = "6", on_error = "7" }, new { }),
            MakeEnvelopeStep(3, "MOVE", "MOVE_TO_INVENTORY_SHELF",
                new() { ["target"] = "${selected_shelf.start_endpoint}" },
                new Dictionary<string, string> { ["move_status"] = "move_status", ["final_pose"] = "current_pose" },
                new { on_success = "4", on_error = "7", on_timeout = "7" }, new { }),
            MakeEnvelopeStep(4, "SCAN", "Quét sách trên kệ", new(),
                new Dictionary<string, string> { ["scanned_items"] = "scanned_items" },
                new { on_success = "5", on_error = "7", on_timeout = "7" }, new { }),
            MakeEnvelopeStep(5, "PROCESS_DATA", "VERIFY_SCANNED_BOOKS",
                new() { ["action"] = "VERIFY_BOOK", ["payload"] = new { shelf_id = "${selected_shelf.shelf_id}", scanned_items = "${scanned_items}" }, ["timeout_sec"] = 10 }, null,
                new { on_success = "1", on_error = "7" }, new { }),
            MakeEnvelopeStep(6, "END", "INVENTORY_SUCCEEDED",
                new() { ["result_status"] = "SUCCEEDED", ["message"] = "Kiểm kê hoàn tất." }, null, new { }, new { }),
            MakeEnvelopeStep(7, "END", "INVENTORY_FAILED",
                new() { ["result_status"] = "FAILED", ["message"] = "Kiểm kê không hoàn tất." }, null, new { }, new { })
        }),
        new("library-patrol", "Library Patrol", "Tuần tra các điểm được chọn.", "SYSTEM", "LIBRARY_PATROL", new[]
        {
            MakeEnvelopeStep(1, "PROCESS_DATA", "Chọn điểm tuần tra",
                new() { ["action"] = "ADVANCE_PATROL_ENDPOINT", ["payload"] = new { target_endpoints = Array.Empty<object>() } },
                new Dictionary<string, string> { ["data.selected_endpoint"] = "selected_endpoint", ["data.has_next"] = "has_next" },
                new { on_success = "2", on_error = "6" }, new { }),
            MakeEnvelopeStep(2, "EVALUATE", "Kiểm tra điểm tiếp theo",
                new() { ["left"] = "${has_next}", ["operator"] = "EQUAL", ["right"] = true }, null,
                new { on_true = "3", on_false = "5", on_error = "6" }, new { }),
            MakeEnvelopeStep(3, "MOVE", "Di chuyển đến điểm tuần tra",
                new() { ["target"] = "${selected_endpoint}", ["speed_mode"] = "PATROL" },
                new Dictionary<string, string> { ["move_status"] = "move_status", ["final_pose"] = "final_pose" },
                new { on_success = "4", on_error = "6" }, new { }),
            MakeEnvelopeStep(4, "CAPTURE_IMAGE", "Chụp ảnh", new(), null,
                new { on_success = "1", on_error = "6" }, new { }),
            MakeEnvelopeStep(5, "END", "Kết thúc thành công",
                new() { ["result_status"] = "SUCCEEDED", ["message"] = "Robot đã thực hiện hết các điểm tuần tra." }, null, new { }, new { }),
            MakeEnvelopeStep(6, "END", "Kết thúc thất bại",
                new() { ["result_status"] = "FAILED", ["message"] = "Tuần tra không hoàn tất." }, null, new { }, new { })
        }),
        new("misplaced-book-detection", "Phát hiện sách sai vị trí", "Quét barcode tại kệ và ghi nhận các bản sao sai kệ.", "GENERAL", "MISPLACED_BOOK_DETECTION", new[]
        {
            MakeStep(1, "MOVE", "M10", new() { ["endpoint_name"] = "Kệ A3", ["transitions"] = new { on_success = "2", on_error = "11" } }),
            MakeStep(2, "SCAN", "M20", new() { ["sensor"] = "camera", ["device"] = "imx500", ["output_key"] = "scanned_code", ["timeout_sec"] = 15, ["transitions"] = new { on_success = "3", on_timeout = "6", on_error = "11" } }),
            MakeStep(3, "PROCESS_DATA", "M30", new() { ["action"] = "RECORD_INVENTORY", ["payload"] = new { barcode = "${scanned_code}", shelf_code = "A3", job_id = "${job_id}", execution_mode = "${execution_mode}" }, ["output_mapping"] = new { data = "last_inventory_scan" }, ["transitions"] = new { on_success = "4", on_error = "11" } }),
            MakeStep(4, "EVALUATE", "M32", new() { ["left"] = "${last_inventory_scan.misplaced}", ["operator"] = "EQUAL", ["right"] = true, ["transitions"] = new { on_true = "5", on_false = "6" } }),
            MakeStep(5, "PROCESS_DATA", "M35", new() { ["action"] = "ADD_INVENTORY_ISSUE", ["payload"] = new { issue_type = "MISPLACED", barcode = "${last_inventory_scan.barcode}", scanned_at = "${last_inventory_scan.scannedAt}", job_id = "${job_id}", execution_mode = "${execution_mode}" }, ["transitions"] = new { on_success = "6", on_error = "11" } }),
            MakeStep(6, "WAIT", "M40", new() { ["wait_for"] = "USER_TOUCH", ["event_type"] = "INVENTORY_ACTION", ["allowed_values"] = new[] { "CONTINUE", "DONE" }, ["result_variable"] = "inventory_action", ["timeout_sec"] = 300, ["transitions"] = new { on_event = "7", on_timeout = "11" } }),
            MakeStep(7, "EVALUATE", "M45", new() { ["left"] = "${inventory_action}", ["operator"] = "EQUAL", ["right"] = "DONE", ["transitions"] = new { on_true = "8", on_false = "2" } }),
            MakeStep(8, "PROCESS_DATA", "M50", new() { ["action"] = "FINALIZE_INVENTORY", ["payload"] = new { job_id = "${job_id}", execution_mode = "${execution_mode}", shelf_code = "A3", report_type = "MISPLACED_BOOK_DETECTION" }, ["transitions"] = new { on_success = "9", on_error = "11" } }),
            MakeStep(9, "NOTIFY", "M55", new() { ["channel"] = "SPEAKER_TTS", ["content"] = "Misplaced book scan completed.", ["transitions"] = new { on_success = "10", on_error = "11" } }),
            MakeStep(10, "END", "M70", new() { ["status"] = "SUCCEEDED" }),
            MakeStep(11, "END", "M80", new() { ["status"] = "FAILED" })
        })
    ];

    private static WorkflowTemplateResponse CreateReturnAndChargingTemplate() =>
        new("robot-return-charging", "Robot Return & Charging", "Đưa robot về điểm sạc.",
            "SYSTEM", "ROBOT_RETURN_AND_CHARGING", new[]
            {
                MakeEnvelopeStep(1, "MOVE", "Di chuyển đến điểm sạc",
                    new() { ["target"] = new { x = 2.0, y = 3.0, theta = 0.0 } },
                    new Dictionary<string, string> { ["move_status"] = "move_status", ["final_pose"] = "final_pose" },
                    new { on_success = "2", on_error = "4" }, new { }),
                MakeEnvelopeStep(2, "NOTIFY", "Thông báo kết nối sạc",
                    new() { ["channel"] = "SPEAKER_TTS", ["content"] = "Robot đã đến điểm sạc. Vui lòng kết nối bộ sạc." },
                    null, new { on_success = "3", on_error = "4" }, new { }),
                MakeEnvelopeStep(3, "END", "Kết thúc thành công",
                    new() { ["result_status"] = "SUCCEEDED", ["message"] = "Robot đã đến điểm sạc." }, null, new { }, new { }),
                new WorkflowTemplateStep(4, "END", "Kết thúc thất bại", Config(new {
                    sequence = "4", type = "END", name = "Kết thúc thất bại",
                    @params = new { result_status = "FAILED", message = "Robot chưa hoàn tất nhiệm vụ về điểm sạc." },
                    output_mapping = new { }, transitions = new { }, policy = new { } }))
            });

    private static WorkflowTemplateResponse CreateFacilityGuidanceTemplate()
    {
        var steps = FacilityGuidanceWorkflow.CreateSteps()
            .Select((step, index) =>
            {
                var type = (string)step["type"]!;
                var name = step.TryGetValue("name", out var configuredName) && configuredName is string stepName
                    ? stepName : $"{type} {index + 1}";
                var configuration = step
                    .Where(item => item.Key != "name")
                    .ToDictionary(item => item.Key, item => item.Value);
                return new WorkflowTemplateStep(
                    index + 1,
                    type,
                    name,
                    JsonSerializer.SerializeToElement(configuration));
            })
            .ToList();

        return new WorkflowTemplateResponse(
            "search-guide-facility",
            "Tìm và hướng dẫn đến facility",
            "Dẫn người đọc đến địa điểm đã chọn và thông báo khi đến nơi.",
            FacilityGuidanceWorkflow.Type,
            FacilityGuidanceWorkflow.Code,
            steps);
    }
}

