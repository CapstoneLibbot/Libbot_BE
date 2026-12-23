namespace LiBot.Application.Models;

public static class FacilityGuidanceWorkflow
{
    public const string Type = "SYSTEM";
    public const string Code = "SEARCH_AND_GUIDE_TO_FACILITY";

    public static IReadOnlyList<IReadOnlyDictionary<string, object?>> CreateSteps() =>
    [
        Step("1", "NOTIFY", "Thông báo bắt đầu dẫn đường", new()
        {
            ["channel"] = "SPEAKER_TTS",
            ["content"] = "Mời bạn đi theo tôi."
        }, Success("2", "7")),
        Step("2", "WAIT", "Chờ đọc thông báo bắt đầu", new()
        {
            ["duration_sec"] = 2
        }, Success("3", "7")),
        Step("3", "MOVE", "Di chuyển đến khu vực", new()
        {
            ["target"] = "${endpoint}"
        }, Success("4", "7")),
        Step("4", "NOTIFY", "Thông báo đã đến khu vực", new()
        {
            ["channel"] = "SPEAKER_TTS",
            ["content"] = "Đã đến khu vực cần tìm."
        }, Success("5", "7")),
        Step("5", "WAIT", "Chờ đọc thông báo tới nơi", new()
        {
            ["duration_sec"] = 4
        }, Success("6", "7")),
        Step("6", "END", "Kết thúc thành công", new()
        {
            ["result_status"] = "SUCCEEDED",
            ["message"] = "Đã dẫn đến khu vực."
        }, new Dictionary<string, object?>()),
        Step("7", "END", "Kết thúc thất bại", new()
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
            ["sequence"] = id,
            ["type"] = type,
            ["name"] = name,
            ["params"] = parameters,
            ["output_mapping"] = type == "MOVE"
                ? new Dictionary<string, object?> { ["move_status"] = "move_status", ["final_pose"] = "current_pose" }
                : new Dictionary<string, object?>(),
            ["transitions"] = transitions,
            ["policy"] = new Dictionary<string, object?>()
        };

    private static Dictionary<string, object?> Success(string next, string fail) =>
        new() { ["on_success"] = next, ["on_error"] = fail };
}
