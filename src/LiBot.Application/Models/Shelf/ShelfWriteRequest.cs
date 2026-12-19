namespace LiBot.Application.Models.Shelf;

public class ShelfWriteRequest(Guid AisleId,
    string Name, string? Description = null, string Status = "Active")
{
    public Guid AisleId { get; } = AisleId;
    public string Name { get; } = Name;
    public string? Description { get; } = Description;
    public string Status { get; } = Status;
}
