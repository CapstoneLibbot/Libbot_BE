using LiBot.Domain.Enums;

namespace LiBot.Application.Workflow;

public sealed record WorkflowTypeMetadataResponse(
    string Code,
    string Label,
    bool IsSystem,
    bool IsStructureLocked,
    IReadOnlyList<string> AllowedStepTypes);

public sealed record WorkflowMetadataResponse(
    IReadOnlyList<WorkflowTypeMetadataResponse> WorkflowTypes,
    IReadOnlyList<string> CustomAllowedStepTypes);

public static class WorkflowTypeCatalog
{
    public static readonly IReadOnlyList<string> CustomAllowedStepTypes =
    [
        "MOVE",
        "WAIT",
        "NOTIFY",
        "OPEN_CAMERA",
        "CAPTURE_IMAGE",
        "END",
    ];

    private static readonly HashSet<string> CustomAllowedSet =
        new(CustomAllowedStepTypes, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> SystemTypeCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(WorkflowType.SEARCH_AND_GUIDE_TO_BOOK),
        nameof(WorkflowType.SEARCH_AND_GUIDE_TO_FACILITY),
        nameof(WorkflowType.BOOKSHELF_INVENTORY),
        nameof(WorkflowType.LIBRARY_PATROL),
        nameof(WorkflowType.ROBOT_RETURN_AND_CHARGING),
    };

    public static bool TryNormalize(string? rawType, out string normalizedType)
    {
        if (string.IsNullOrWhiteSpace(rawType) || string.Equals(rawType.Trim(), "CUSTOM", StringComparison.OrdinalIgnoreCase))
        {
            normalizedType = nameof(WorkflowType.GENERAL);
            return true;
        }

        var trimmed = rawType.Trim();
        if (Enum.TryParse<WorkflowType>(trimmed, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
        {
            normalizedType = parsed.ToString();
            return true;
        }

        normalizedType = string.Empty;
        return false;
    }

    public static bool IsSystemWorkflow(string? type) =>
        !string.IsNullOrWhiteSpace(type) && SystemTypeCodes.Contains(type.Trim());

    public static bool IsCustomStepAllowed(string? stepType) =>
        !string.IsNullOrWhiteSpace(stepType) && CustomAllowedSet.Contains(stepType.Trim());

    public static WorkflowMetadataResponse GetMetadata() =>
        new(
            WorkflowTypes:
            [
                new(nameof(WorkflowType.GENERAL), "Quy trình tùy chỉnh", IsSystem: false, IsStructureLocked: false, CustomAllowedStepTypes),
                new(nameof(WorkflowType.SEARCH_AND_GUIDE_TO_BOOK), "Tìm và hướng dẫn tới sách", IsSystem: true, IsStructureLocked: true, ["MOVE", "NOTIFY", "END"]),
                new(nameof(WorkflowType.SEARCH_AND_GUIDE_TO_FACILITY), "Tìm và hướng dẫn đến khu vực", IsSystem: true, IsStructureLocked: true, ["MOVE", "NOTIFY", "END"]),
                new(nameof(WorkflowType.BOOKSHELF_INVENTORY), "Kiểm kê kệ sách", IsSystem: true, IsStructureLocked: true, ["PROCESS_DATA", "EVALUATE", "MOVE", "SCAN", "NOTIFY", "END"]),
                new(nameof(WorkflowType.LIBRARY_PATROL), "Tuần tra thư viện", IsSystem: true, IsStructureLocked: true, ["PROCESS_DATA", "EVALUATE", "MOVE", "NOTIFY", "END"]),
                new(nameof(WorkflowType.ROBOT_RETURN_AND_CHARGING), "Đưa robot về trạm sạc", IsSystem: true, IsStructureLocked: true, ["MOVE", "WAIT", "DISPLAY", "NOTIFY", "END"]),
            ],
            CustomAllowedStepTypes: CustomAllowedStepTypes);
}
