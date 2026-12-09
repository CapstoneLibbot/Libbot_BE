using LiBot.Domain.Enums;
using LiBot.Domain.Workflow;

namespace LiBot.Application.Workflow;

public sealed record WorkflowTypeMetadataResponse(
    string Code,
    string Label,
    bool IsSystem,
    bool IsStructureLocked,
    IReadOnlyList<string> AllowedStepTypes);

public sealed record SystemWorkflowMetadataResponse(
    string Code,
    string Label,
    IReadOnlyList<string> AllowedStepTypes);

public sealed record WorkflowMetadataResponse(
    IReadOnlyList<WorkflowTypeMetadataResponse> WorkflowTypes,
    IReadOnlyList<string> CustomAllowedStepTypes,
    IReadOnlyList<SystemWorkflowMetadataResponse> SystemWorkflows);

public static class WorkflowTypeCatalog
{
    public static readonly IReadOnlyList<string> CustomAllowedStepTypes =
    [
        "MOVE",
        "WAIT",
        "NOTIFY",
        "CAPTURE_IMAGE",
        "END",
    ];

    public static readonly IReadOnlyList<string> SystemAllowedStepTypes =
    [
        "PROCESS_DATA",
        "EVALUATE",
        "MOVE",
        "SCAN",
        "WAIT",
        "DISPLAY",
        "NOTIFY",
        "OPEN_CAMERA",
        "CAPTURE_IMAGE",
        "END",
    ];

    private static readonly HashSet<string> CustomAllowedSet =
        new(CustomAllowedStepTypes, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> SystemCodeSet =
        new(SystemWorkflowCodes.All, StringComparer.OrdinalIgnoreCase);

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
        !string.IsNullOrWhiteSpace(type) &&
        string.Equals(type.Trim(), nameof(WorkflowType.SYSTEM), StringComparison.OrdinalIgnoreCase);

    public static bool IsSystemCode(string? code) =>
        !string.IsNullOrWhiteSpace(code) && SystemCodeSet.Contains(code.Trim());

    public static bool IsCustomStepAllowed(string? stepType) =>
        !string.IsNullOrWhiteSpace(stepType) && CustomAllowedSet.Contains(stepType.Trim());

    public static WorkflowMetadataResponse GetMetadata() =>
        new(
            WorkflowTypes:
            [
                new(nameof(WorkflowType.GENERAL), "Quy trình tùy chỉnh", IsSystem: false, IsStructureLocked: false, CustomAllowedStepTypes),
                new(nameof(WorkflowType.SYSTEM), "Quy trình hệ thống", IsSystem: true, IsStructureLocked: true, SystemAllowedStepTypes),
            ],
            CustomAllowedStepTypes: CustomAllowedStepTypes,
            SystemWorkflows:
            [
                new(SystemWorkflowCodes.SearchAndGuideToBook, "Tìm và hướng dẫn tới sách", ["MOVE", "NOTIFY", "END"]),
                new(SystemWorkflowCodes.SearchAndGuideToFacility, "Tìm và hướng dẫn đến khu vực", ["MOVE", "NOTIFY", "END"]),
                new(SystemWorkflowCodes.BookshelfInventory, "Kiểm kê kệ sách", ["PROCESS_DATA", "EVALUATE", "MOVE", "SCAN", "NOTIFY", "END"]),
                new(SystemWorkflowCodes.LibraryPatrol, "Tuần tra thư viện", ["PROCESS_DATA", "EVALUATE", "MOVE", "NOTIFY", "END"]),
                new(SystemWorkflowCodes.RobotReturnAndCharging, "Đưa robot về trạm sạc", ["MOVE", "WAIT", "DISPLAY", "NOTIFY", "END"]),
            ]);
}
