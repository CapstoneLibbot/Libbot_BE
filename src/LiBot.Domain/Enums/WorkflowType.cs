namespace LiBot.Domain.Enums;

/// <summary>
/// Standardized workflow categories separating fixed-structure system flows from user custom flows.
/// </summary>
public enum WorkflowType
{
    GENERAL = 0,
    SEARCH_AND_GUIDE_TO_BOOK = 1,
    SEARCH_AND_GUIDE_TO_FACILITY = 2,
    BOOKSHELF_INVENTORY = 3,
    LIBRARY_PATROL = 4,
    ROBOT_RETURN_AND_CHARGING = 5,
}
