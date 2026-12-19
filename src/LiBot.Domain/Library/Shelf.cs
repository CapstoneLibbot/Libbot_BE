using LiBot.Domain.Common;
using LiBot.Domain.Enums;

namespace LiBot.Domain.Library;

public class Shelf : Entity
{
    public Guid AisleId { get; private set; }
    public string Name { get; private set; }
    public string? Description { get; private set; }
    public ShelfStatus Status { get; private set; } = ShelfStatus.Active;

    private Shelf()
    {
        Name = string.Empty;
    }

    public Shelf(Guid aisleId, string name,
        string? description = null, ShelfStatus status = ShelfStatus.Active)
    {
        if (aisleId == Guid.Empty)
            throw new ArgumentException("Aisle id is required.", nameof(aisleId));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Shelf name is required.", nameof(name));
        AisleId = aisleId;
        Name = name.Trim();
        Description = description?.Trim();
        Status = status;
    }

    public void Update(Guid aisleId, string name,
        string? description, ShelfStatus status)
    {
        var updated = new Shelf(aisleId, name, description, status);
        AisleId = updated.AisleId;
        Name = updated.Name;
        Description = updated.Description;
        Status = updated.Status;
        SetUpdated();
    }
}
