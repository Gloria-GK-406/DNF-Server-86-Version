namespace Dfo.Server.Protocol.Game.DropItem;

internal sealed class DropItemResponseEncoder : GameCmdMessageEncoder<DropItemResponse>
{
    private const byte CannotDrop = 0x11;

    // A21 reads the list even on failure to release pending inventory operations.
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(DropItemResponse message) =>
        OnePayload(message, new byte[] { 0, CannotDrop, (byte)message.Space });
}
