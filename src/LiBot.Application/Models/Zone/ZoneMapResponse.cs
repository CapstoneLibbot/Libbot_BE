namespace LiBot.Application.Models.Zone;

public class ZoneMapResponse(Guid Id, string Name, string Status, int? Width, int? Height)
{
    public Guid Id { get; } = Id;
    public string Name { get; } = Name;
    public string Status { get; } = Status;
    public int? Width { get; } = Width;
    public int? Height { get; } = Height;
}
