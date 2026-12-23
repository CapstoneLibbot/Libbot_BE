using System.Text.Json;
using LiBot.Application.Models;

namespace LiBot.Application.Workflow;

public static class WorkflowTemplates
{
    private static JsonElement Config(object value) => JsonSerializer.SerializeToElement(value);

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
            MakeEnvelopeStep(1, "NOTIFY", "Thông báo bắt đầu dẫn đường",
                new() { ["channel"] = "SPEAKER_TTS", ["content"] = "Mời bạn đi theo tôi." },
                null,
                new { on_success = "2", on_error = "7" }, new { }),
            MakeEnvelopeStep(2, "WAIT", "Chờ đọc thông báo bắt đầu",
                new() { ["duration_sec"] = 2 },
                null,
                new { on_success = "3", on_error = "7" }, new { }),
            MakeEnvelopeStep(3, "MOVE", "Di chuyển đến kệ sách",
                new() { ["target"] = "${endpoint}" },
                new { move_status = "move_status", final_pose = "current_pose" },
                new { on_success = "4", on_error = "7" }, new { }),
            MakeEnvelopeStep(4, "NOTIFY", "Thông báo đã đến kệ sách",
                new() { ["channel"] = "SPEAKER_TTS", ["content_template"] = "Đã đến vị trí sách {BookTitle}." },
                null,
                new { on_success = "5", on_error = "7" }, new { }),
            MakeEnvelopeStep(5, "WAIT", "Chờ đọc thông báo tới nơi",
                new() { ["duration_sec"] = 4 },
                null,
                new { on_success = "6", on_error = "7" }, new { }),
            MakeEnvelopeStep(6, "END", "Kết thúc thành công",
                new() { ["result_status"] = "SUCCEEDED", ["message"] = "Đã dẫn đến vị trí sách." },
                null,
                new { }, new { }),
            MakeEnvelopeStep(7, "END", "Kết thúc thất bại",
                new() { ["result_status"] = "FAILED", ["message"] = "Không hoàn thành dẫn đường đến sách." },
                null,
                new { }, new { })
        }),
        CreateFacilityGuidanceTemplate(),
        new("bookshelf-inventory", "Kiểm kê kệ sách", "Di chuyển tới từng kệ đã chọn, quét gáy sách và đối soát.", "SYSTEM", "BOOKSHELF_INVENTORY", new[]
        {
            MakeEnvelopeStep(1, "MOVE", "Di chuyển tới đầu kệ",
                new() { ["target"] = "${shelf.start_endpoint}" },
                new Dictionary<string, string> { ["move_status"] = "move_status", ["final_pose"] = "current_pose" },
                new { on_success = "2", on_error = "4" }, new { }),
            MakeEnvelopeStep(2, "SCAN", "Quét dọc kệ sách",
                new(),
                new Dictionary<string, string> { ["scanned_items"] = "scanned_items", ["missing_qr_books"] = "missing_qr_books" },
                new { on_success = "3", on_error = "4" }, new { }),
            MakeEnvelopeStep(3, "PROCESS_DATA", "Đối soát sách trên kệ",
                new() { ["action"] = "VERIFY_BOOK" },
                null,
                new { on_success = "4", on_error = "4" }, new { }),
            MakeEnvelopeStep(4, "END", "Kết thúc kiểm kê",
                new() { ["result_status"] = "SUCCEEDED", ["message"] = "Kiểm kê hoàn tất." },
                null,
                new { }, new { })
        }),
        new("library-patrol", "Tuần tra thư viện", "Di chuyển qua từng điểm đã chọn và chụp ảnh báo cáo.", "SYSTEM", "LIBRARY_PATROL", new[]
        {
            MakeEnvelopeStep(1, "MOVE", "Di chuyển đến điểm tuần tra",
                new() { ["target"] = "${endpoint}" },
                new Dictionary<string, string> { ["move_status"] = "move_status", ["final_pose"] = "final_pose" },
                new { on_success = "2", on_error = "3" }, new { }),
            MakeEnvelopeStep(2, "CAPTURE_IMAGE", "Chụp ảnh điểm tuần tra",
                new(),
                null,
                new { on_success = "3", on_error = "3" }, new { }),
            MakeEnvelopeStep(3, "END", "Kết thúc tuần tra",
                new() { ["result_status"] = "SUCCEEDED", ["message"] = "Robot đã thực hiện hết các điểm tuần tra." },
                null,
                new { }, new { })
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
                MakeEnvelopeStep(4, "END", "Kết thúc thất bại",
                    new() { ["result_status"] = "FAILED", ["message"] = "Robot chưa hoàn tất nhiệm vụ về điểm sạc." }, null, new { }, new { })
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
