namespace LiBot.Domain.Workflow;

/// <summary>
/// Fixed business codes identifying built-in system workflows.
/// </summary>
public static class SystemWorkflowCodes
{
    public const string SearchAndGuideToBook = "SEARCH_AND_GUIDE_TO_BOOK";
    public const string SearchAndGuideToFacility = "SEARCH_AND_GUIDE_TO_FACILITY";
    public const string BookshelfInventory = "BOOKSHELF_INVENTORY";
    public const string LibraryPatrol = "LIBRARY_PATROL";
    public const string RobotReturnAndCharging = "ROBOT_RETURN_AND_CHARGING";

    public static readonly IReadOnlyList<string> All =
    [
        SearchAndGuideToBook,
        SearchAndGuideToFacility,
        BookshelfInventory,
        LibraryPatrol,
        RobotReturnAndCharging,
    ];
}
