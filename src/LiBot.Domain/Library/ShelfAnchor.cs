using LiBot.Domain.Common;

namespace LiBot.Domain.Library;

public class ShelfAnchor : Entity
{
    public Guid ShelfId { get; private set; }
    public Guid MapId { get; private set; }
    public Guid StartEndpointId { get; private set; }
    public Guid EndEndpointId { get; private set; }

    private ShelfAnchor() { }

    public ShelfAnchor(Guid shelfId, Guid mapId, Guid startEndpointId, Guid endEndpointId)
    {
        if (shelfId == Guid.Empty)
            throw new ArgumentException("Shelf id is required.", nameof(shelfId));
        if (mapId == Guid.Empty)
            throw new ArgumentException("Map id is required.", nameof(mapId));
        if (startEndpointId == Guid.Empty || endEndpointId == Guid.Empty)
            throw new ArgumentException("Start and end endpoint ids are required.");

        ShelfId = shelfId;
        MapId = mapId;
        StartEndpointId = startEndpointId;
        EndEndpointId = endEndpointId;
    }

    public void UpdateEndpoints(Guid startEndpointId, Guid endEndpointId)
    {
        if (startEndpointId == Guid.Empty || endEndpointId == Guid.Empty)
            throw new ArgumentException("Start and end endpoint ids are required.");

        StartEndpointId = startEndpointId;
        EndEndpointId = endEndpointId;
        SetUpdated();
    }
}
