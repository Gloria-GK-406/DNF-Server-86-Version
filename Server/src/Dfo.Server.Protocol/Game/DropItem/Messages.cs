using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.DropItem;

public sealed record DropItemRequest(GameMessageMetadata Metadata, ushort X, ushort Y,
    GameSlot Slot, uint Count, byte Unknown11) : IClientNetworkMessage
{
    public ClientMessageType MessageType => ClientMessageType.GameDropItem;
}

public sealed record DropItemResponse(InventoryContainerType Space) : IGameCmdMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameDropItem;
}
