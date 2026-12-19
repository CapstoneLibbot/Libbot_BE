using ShelfEntity = LiBot.Domain.Library.Shelf;

namespace LiBot.Application.Models.Shelf;

public class ShelfDto : LibraryResourceDto<ShelfEntity>
{
    public Guid AisleId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Status { get; set; } = "Active";
    public override ShelfEntity ToEntity() => new(AisleId, Name, Description,
        Enum.TryParse<LiBot.Domain.Enums.ShelfStatus>(Status, true, out var status)
            ? status : LiBot.Domain.Enums.ShelfStatus.Active);
}
