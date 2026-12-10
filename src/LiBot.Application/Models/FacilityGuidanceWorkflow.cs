namespace LiBot.Application.Models;

public static class FacilityGuidanceWorkflow
{
    public const string Type = "SYSTEM";
    public const string Code = "SEARCH_AND_GUIDE_TO_FACILITY";

    public static IReadOnlyList<IReadOnlyDictionary<string, object?>> CreateSteps() =>
    [
        Step("1", "MOVE", "Di chuyển đến khu vực", new()
        {
            ["target"] = "${endpoint}"
        }, new Dictionary<string, object?>
        {
            ["on_success"] = "2",
            ["on_error"] = "4"
        }),
        Step("2", "NOTIFY", "Thông báo đã đến khu vực", new()
        {
            ["channel"] = "SPEAKER_TTS",
            ["content"] = "Đã đến khu vực cần tìm."
        }, Success("3")),
        Step("3", "END", "Kết thúc thành công", new()
        {
            ["result_status"] = "SUCCEEDED",
            ["message"] = "Đã dẫn đến khu vực."
        }, new Dictionary<string, object?>()),
        Step("4", "END", "Kết thúc thất bại", new()
        {
            ["result_status"] = "FAILED",
            ["message"] = "Không hoàn thành dẫn đường đến khu vực."
        }, new Dictionary<string, object?>())
    ];

    private static IReadOnlyDictionary<string, object?> Step(
        string id,
        string type,
        string name,
        Dictionary<string, object?> parameters,
        Dictionary<string, object?> transitions) =>
        new Dictionary<string, object?>
        {
            ["id"] = id,
            ["type"] = type,
            ["name"] = name,
            ["params"] = parameters,
            ["output_mapping"] = type == "MOVE" ? new Dictionary<string, object?> { ["move_status"] = "move_status", ["final_pose"] = "current_pose" } : new Dictionary<string, object?>(),
            ["transitions"] = transitions,
            ["policy"] = new Dictionary<string, object?>()
        };

    private static Dictionary<string, object?> Success(string next) => new() { ["on_success"] = next, ["on_error"] = "4" };
}
