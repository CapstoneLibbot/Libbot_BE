namespace LiBot.Application.Models.Shelf;

public enum ShelfDeleteResult
{
    Deleted,
    NotFound,
    HasInventoryReferences
}
