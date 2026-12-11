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
        new("library-patrol", "Library Patrol", "Patrol an ordered set of active map endpoints using Nav2 MPPI obstacle avoidance, capture endpoint photos, record route coverage and notify librarians.", "SYSTEM", "LIBRARY_PATROL", new[]
        {
            MakeEnvelopeStep(1, "PROCESS_DATA", "PATROL_SCOPE",
                new() { ["action"] = "PATROL_SCOPE", ["payload"] = new { job_id = "${job_id}", execution_mode = "${execution_mode}", map_id = "${map_id}", floor_id = "${floor_id}", scope_type = "${scope_type}", target_endpoints = "${target_endpoints}" } },
                new Dictionary<string, string> { ["data.map_id"] = "map_id", ["data.floor_id"] = "floor_id", ["data.scope_type"] = "scope_type", ["data.target_endpoints"] = "target_endpoints" },
                new { on_success = "2", on_error = "10" }),
            MakeEnvelopeStep(2, "PROCESS_DATA", "BUILD_PATROL_COVERAGE_PLAN",
                new() { ["action"] = "BUILD_PATROL_COVERAGE_PLAN", ["payload"] = new { job_id = "${job_id}", execution_mode = "${execution_mode}", map_id = "${map_id}", target_endpoints = "${target_endpoints}", remaining_paths = "${remaining_paths}", current_pose = "${current_pose}" } },
                new Dictionary<string, string> { ["data.current_endpoint"] = "current_endpoint", ["data.next_endpoint"] = "next_endpoint", ["data.current_path"] = "current_path", ["data.remaining_paths"] = "remaining_paths", ["data.remaining_paths_count"] = "remaining_paths_count", ["data.total_paths"] = "total_paths" },
                new { on_success = "3", on_error = "10" }),
            MakeEnvelopeStep(3, "MOVE", "MOVE_TO_PATROL_ENDPOINT",
                new() { ["target"] = "${current_path.target}", ["path_id"] = "${current_path.path_id}", ["speed_mode"] = "PATROL", ["scan_while_moving"] = false, ["obstacle_policy"] = "REROUTE", ["continue_on_failure"] = true, ["timeout_sec"] = 180 },
                new Dictionary<string, string> { ["actual_distance_m"] = "actual_distance_m", ["move_status"] = "move_status", ["message"] = "move_message", ["final_pose"] = "current_pose" },
                new { on_success = "4", on_error = "4", on_timeout = "4" },
                new { max_attempts = 1, timeout_sec = 180 }),
            MakeEnvelopeStep(4, "PROCESS_DATA", "CAPTURE_PATROL_ENDPOINT",
                new() { ["action"] = "CAPTURE_PATROL_ENDPOINT", ["payload"] = new { job_id = "${job_id}", execution_mode = "${execution_mode}", path_id = "${current_path.path_id}", endpoint_id = "${current_path.target.endpoint_id}", endpoint_name = "${current_path.target.name}", move_status = "${move_status}" } },
                new Dictionary<string, string> { ["data"] = "endpoint_capture" },
                new { on_success = "5", on_error = "5" }),
            MakeEnvelopeStep(5, "PROCESS_DATA", "UPDATE_PATH_COVERAGE",
                new() { ["action"] = "UPDATE_PATH_COVERAGE", ["payload"] = new { job_id = "${job_id}", execution_mode = "${execution_mode}", planned_path_count = "${total_paths}", path_id = "${current_path.path_id}", from_endpoint_id = "${current_path.from_endpoint.endpoint_id}", from_endpoint_name = "${current_path.from_endpoint.name}", to_endpoint_id = "${current_path.target.endpoint_id}", to_endpoint_name = "${current_path.target.name}", status = "AUTO", move_status = "${move_status}", move_message = "${move_message}", actual_distance_m = "${actual_distance_m}", remaining_paths = "${remaining_paths}" } },
                new Dictionary<string, string> { ["data.coverage"] = "patrol_coverage", ["data.remaining_paths"] = "remaining_paths", ["data.remaining_paths_count"] = "remaining_paths_count" },
                new { on_success = "6", on_error = "10" }),
            MakeEnvelopeStep(6, "EVALUATE", "CHECK_REMAINING_PATROL_PATHS",
                new() { ["left"] = "${remaining_paths_count}", ["operator"] = "GREATER_THAN", ["right"] = 0 },
                null,
                new { on_true = "2", on_false = "7", on_error = "10" }),
            MakeEnvelopeStep(7, "PROCESS_DATA", "GENERATE_PATROL_REPORT",
                new() { ["action"] = "GENERATE_PATROL_REPORT", ["payload"] = new { job_id = "${job_id}", execution_mode = "${execution_mode}", map_id = "${map_id}", floor_id = "${floor_id}", target_endpoints = "${target_endpoints}", status = "COMPLETED" } },
                new Dictionary<string, string> { ["data"] = "patrol_report" },
                new { on_success = "8", on_error = "10" }),
            MakeEnvelopeStep(8, "NOTIFY", "NOTIFY_PATROL_COMPLETED",
                new() { ["channel"] = "LIBRARIAN_WS", ["event_type"] = "PATROL_COMPLETED", ["content"] = "Library patrol completed.", ["payload"] = "${patrol_report}" },
                null,
                new { on_success = "9", on_error = "10" }),
            MakeEnvelopeStep(9, "END", "PATROL_SUCCEEDED",
                new() { ["result_status"] = "SUCCEEDED", ["output"] = new { report = "${patrol_report}", coverage = "${patrol_coverage}" } }, null, new { }),
            MakeEnvelopeStep(10, "PROCESS_DATA", "GENERATE_PARTIAL_PATROL_REPORT",
                new() { ["action"] = "GENERATE_PATROL_REPORT", ["payload"] = new { job_id = "${job_id}", execution_mode = "${execution_mode}", map_id = "${map_id}", floor_id = "${floor_id}", target_endpoints = "${target_endpoints}", status = "FAILED" } },
                new Dictionary<string, string> { ["data"] = "patrol_report" },
                new { on_success = "11", on_error = "11" }),
            MakeEnvelopeStep(11, "NOTIFY", "NOTIFY_PATROL_FAILED",
                new() { ["channel"] = "LIBRARIAN_WS", ["event_type"] = "PATROL_FAILED", ["content"] = "Library patrol failed. Check the job error and incomplete route.", ["payload"] = "${patrol_report}" },
                null,
                new { on_success = "12", on_error = "12" }),
            MakeEnvelopeStep(12, "END", "PATROL_FAILED",
                new() { ["result_status"] = "FAILED", ["message"] = "Library patrol did not complete." }, null, new { })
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
        new("robot-return-charging", "Robot Return & Charging",
            "Return the physical robot to the active map charger when the battery is low and wait for librarian confirmation.",
            "SYSTEM", "ROBOT_RETURN_AND_CHARGING", new[]
            {
                MakeStep(1, "EVALUATE", "C10", new()
                {
                    ["left"] = "${battery_pct}", ["operator"] = "LESS_THAN_OR_EQUAL", ["right"] = 15,
                    ["transitions"] = new { on_true = "2", on_false = "9" }
                }),
                MakeStep(2, "MOVE", "C20", new()
                {
                    ["target"] = "${charging_endpoint}", ["speed_mode"] = "SLOW_GUIDE",
                    ["obstacle_policy"] = "WAIT_RESUME", ["timeout_sec"] = 300,
                    ["transitions"] = new { on_success = "3", on_error = "10", on_timeout = "10" }
                }),
                MakeStep(3, "DISPLAY", "C30", new()
                {
                    ["ui_screen"] = "CHARGER_CONNECTION_REQUIRED",
                    ["message"] = "Robot is at the charger. Please connect the charging cable.",
                    ["data"] = new { message = "Robot is at the charger. Please connect the charging cable.", battery_pct = "${battery_pct}", confirmation_required = true },
                    ["transitions"] = new { on_success = "4", on_error = "10" }
                }),
                MakeStep(4, "NOTIFY", "C40", new()
                {
                    ["channel"] = "LIBRARIAN_WS", ["event_type"] = "CHARGER_CONNECTION_REQUIRED",
                    ["content"] = "Robot arrived at the charging station. Please connect the charger and confirm in the dashboard.",
                    ["transitions"] = new { on_success = "5", on_error = "10" }
                }),
                MakeStep(5, "WAIT", "C50", new()
                {
                    ["wait_for"] = "USER_TOUCH", ["event_type"] = "CHARGER_CONNECTED",
                    ["allowed_values"] = new[] { "CONFIRMED" }, ["result_variable"] = "charger_connection",
                    ["timeout_sec"] = (object?)null, ["show_ui"] = false,
                    ["prompt"] = "Librarian: confirm that the charging cable is connected.",
                    ["transitions"] = new { on_event = "6", on_cancel = "10" }
                }),
                MakeStep(6, "DISPLAY", "C60", new()
                {
                    ["ui_screen"] = "CHARGER_CONFIRMED",
                    ["message"] = "Charging connection confirmed by the librarian. Robot will remain at the dock.",
                    ["data"] = new { message = "Charging connection confirmed by the librarian. Robot will remain at the dock.", confirmation_source = "LIBRARIAN" },
                    ["transitions"] = new { on_success = "7", on_error = "10" }
                }),
                MakeStep(7, "NOTIFY", "C70", new()
                {
                    ["channel"] = "LIBRARIAN_WS", ["event_type"] = "CHARGER_CONNECTION_CONFIRMED",
                    ["content"] = "Librarian confirmed the charging cable is connected. Robot is waiting at the dock.",
                    ["transitions"] = new { on_success = "8", on_error = "10" }
                }),
                MakeStep(8, "END", "C80", new()
                {
                    ["result_status"] = "SUCCEEDED",
                    ["output"] = new { confirmation_source = "LIBRARIAN", charger_connection = "${charger_connection}" }
                }),
                MakeStep(9, "END", "C90", new() { ["result_status"] = "SUCCEEDED", ["message"] = "Battery recovered above the charging threshold." }),
                MakeStep(10, "END", "C95", new() { ["result_status"] = "FAILED" })
            });

    private static WorkflowTemplateResponse CreateFacilityGuidanceTemplate()
    {
        var steps = FacilityGuidanceWorkflow.CreateSteps()
            .Select((step, index) =>
            {
                var type = (string)step["type"]!;
                var name = (string)step["name"]!;
                var configuration = step
                    .Where(item => item.Key != "name" && item.Key != "type")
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

