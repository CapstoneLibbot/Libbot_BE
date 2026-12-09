namespace LiBot.Application.Models;

public static class FacilityGuidanceWorkflow
{
    public const string Type = "SYSTEM";
    public const string Code = "SEARCH_AND_GUIDE_TO_FACILITY";

    public static IReadOnlyList<IReadOnlyDictionary<string, object?>> CreateSteps() =>
    [
        Step("S1", "MOVE", "Di chuyển đến khu vực", new()
        {
            ["target"] = "${endpoint}",
            ["speed_mode"] = "SLOW_GUIDE",
            ["obstacle_policy"] = "WAIT_RESUME",
            ["timeout_sec"] = 180
        }, new Dictionary<string, object?>
        {
            ["on_success"] = "S2",
            ["on_error"] = "S90",
            ["on_timeout"] = "S90"
        }),
        Step("S2", "NOTIFY", "Thông báo đã đến khu vực", new()
        {
            ["channel"] = "SPEAKER_TTS",
            ["message_type"] = "INFO",
            ["content"] = "Đã đến khu vực ${facility_name}. Mời bạn xem thông tin trên màn hình."
        }, Success("S3")),
        Step("S3", "END", "Kết thúc thành công", new()
        {
            ["result_status"] = "SUCCEEDED",
            ["message"] = "Đã dẫn đến khu vực."
        }, new Dictionary<string, object?>()),
        Step("S90", "END", "Kết thúc thất bại", new()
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
            ["output_mapping"] = new Dictionary<string, object?>(),
            ["transitions"] = transitions,
            ["policy"] = new Dictionary<string, object?>()
        };

    private static Dictionary<string, object?> Success(string next) => new() { ["on_success"] = next, ["on_error"] = "S90" };
}
