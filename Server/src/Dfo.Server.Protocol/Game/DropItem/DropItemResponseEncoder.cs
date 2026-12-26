using System.Buffers.Binary;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.DropItem;

internal sealed class DropItemResponseEncoder : GameCmdMessageEncoder<DropItemResponse>
{
    private const byte CannotDrop = 0x11;

    // A21 reads the list even on failure to release pending inventory operations.
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(DropItemResponse message)
    {
        if (message.Count <= 0) return OnePayload(message, new byte[] { 0, CannotDrop, (byte)message.Space });
        var body = new byte[8];
        body[0] = 1;
        body[1] = (byte)message.Space;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), message.Slot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), message.Count);
        return OnePayload(message, body);
    }
}

internal sealed record PlayerDropNotification(ushort Actor, ushort X, ushort Y, ushort Number,
    InventoryItemState Item, DateTimeOffset At) : IGameNotiMessage
{
    public ServerMessageType MessageType => ServerMessageType.GamePlayerDrop;
}

internal sealed class PlayerDropEncoder : GameNotiMessageEncoder<PlayerDropNotification>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(PlayerDropNotification message)
    {
        using var buffer = new MemoryStream(112);
        using var writer = new BinaryWriter(buffer);
        writer.Write(message.Actor);
        writer.Write(message.X);
        writer.Write(message.Y);
        writer.Write(message.Number);
        GameInventoryItemEntry.Write(writer, message.Item, message.At, InventoryContainerType.Main);
        writer.Write((byte)0);
        writer.Write(message.Actor);
        return OnePayload(message, buffer.ToArray());
    }
}
