using System.Buffers.Binary;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.DropItem;

internal sealed class DropItemMessageDecoder : IGameMessageDecoder
{
    private const int OrdinaryBodyLength = 12;

    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body)
    {
        if (body.Length != OrdinaryBodyLength)
            throw new InvalidDataException(
                $"DROP_ITEM ordinary request requires {OrdinaryBodyLength} body bytes; received {body.Length}.");

        return new DropItemRequest(metadata,
            BinaryPrimitives.ReadUInt16LittleEndian(body),
            BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),
            new GameSlot((InventoryContainerType)body[4], BinaryPrimitives.ReadUInt16LittleEndian(body[5..])),
            BinaryPrimitives.ReadUInt32LittleEndian(body[7..]), body[11]);
    }
}
