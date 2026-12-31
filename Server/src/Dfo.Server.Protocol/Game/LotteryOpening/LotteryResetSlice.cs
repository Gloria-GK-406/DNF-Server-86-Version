using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using System.Buffers.Binary;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Networking;

using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Dispatching;
namespace Dfo.Server.Protocol.Game.LotteryOpening;

public sealed record LotteryResetRequest(GameMessageMetadata Metadata, short Slot, int ItemId) : IEffectSettlementRequest
{
    public ReplayProjectionNeeds MinimumReplayNeeds => ReplayProjectionNeeds.Inventory;
    public ClientMessageType MessageType => ClientMessageType.GameLotteryReset;
}

internal sealed class LotteryResetDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body)
    {
        // A21 sends an opaque 14-byte prefix before the two little-endian fields.
        if (body.Length != 22) throw new InvalidDataException("Invalid lottery reset length.");
        var slot = BinaryPrimitives.ReadInt32LittleEndian(body[14..]);
        var item = BinaryPrimitives.ReadInt32LittleEndian(body[18..]);
        if (slot is < 3 or > short.MaxValue || item <= 0) throw new InvalidDataException("Invalid lottery reset source.");
        return new LotteryResetRequest(metadata, (short)slot, item);
    }
}

public sealed record LotteryResetResponse(bool Success) : IGameCmdMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameLotteryReset;
}

internal sealed class LotteryResetEncoder : GameCmdMessageEncoder<LotteryResetResponse>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(LotteryResetResponse message) =>
        OnePayload(message, Encode(message));

    // A21 009B3DD0 reads a further 13 bytes on success. Preserve its two unused -1 defaults.
    internal static byte[] Encode(LotteryResetResponse message) => message.Success
        ? [1, 0, 0, 0, 0, 1, 255, 255, 255, 255, 255, 255, 255, 255]
        : [0, 1];
}

internal sealed record LotteryProgressMessage(LotteryProgressSnapshot Snapshot) : GameStateSynchronizationMessage, IGameNotiMessage
{
    internal override ushort Type => GameProtocol.LotteryProgressType;
    internal override byte[] EncodeBody()
    {
        // A21 009B4CE0 copies 204 bytes, then visits two groups of four records.
        var body = new byte[204];
        BinaryPrimitives.WriteInt32LittleEndian(body, 2);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), Snapshot.ItemId);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8), Snapshot.NewIndex + 1 ?? -1);
        var offset = 12;
        foreach (var entry in Snapshot.Entries.OrderByDescending(e => e.ItemTemplateId == Snapshot.ItemId).Take(8))
        {
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset), entry.ItemTemplateId);
            var index = 0;
            foreach (var claim in entry.ClaimedRewardIndexes)
            {
                if (claim >= 20 || index >= 20) throw new InvalidDataException("Invalid lottery claim.");
                body[offset + 4 + index++] = (byte)(claim + 1);
            }
            offset += 24;
        }
        return body;
    }
}

public sealed class LotteryResetHandler(ICommandBus commands) : ClientMessageHandler<LotteryResetRequest>, IProtocolCommandMessageHandler<GameLotteryResetCommand>
{
    protected override async ValueTask HandleMessageAsync(NetworkDispatchContext context, LotteryResetRequest message, CancellationToken ct) =>
        _ = await commands.SendAsync(new GameLotteryResetCommand(context, message), ct).ConfigureAwait(false);
}
