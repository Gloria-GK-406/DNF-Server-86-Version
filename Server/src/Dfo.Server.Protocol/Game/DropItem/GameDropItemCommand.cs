using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Protocol.Game.Dungeons;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.DropItem;

public sealed record GameDropItemCommand(NetworkDispatchContext Dispatch, DropItemRequest Input) : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

public sealed class GameDropItemCommandHandler(IGameCommandOutbox outbox,
    ISelectedSessionDomainService sessions, IPlayerDropDomainService drops,
    ICommandWorkUnits units, IPartyService parties, DungeonRunDeliveryRegistry registry,
    IDungeonRunQueryDomainService runs, TimeProvider clock) : ICommandHandler<GameDropItemCommand, bool>
{
    public async ValueTask<bool> HandleAsync(CommandExecutionContext context,
        GameDropItemCommand command, CancellationToken cancellationToken)
    {
        var request = command.Input;
        if (GameRequestFreshness.IsStale(request.Metadata)) return false;
        var connection = command.Dispatch.Connection;
        var actor = sessions.FindByConnection(connection.ConnectionId);
        if (actor is not null && sessions.IsInWorld(actor)
            && request.Slot.Space == InventoryContainerType.Main && request.Count is > 0 and <= int.MaxValue
            && request.Unknown11 == 0 && TryMap(request.Slot, out var slot))
        {
            var count = (int)request.Count;
            var result = await units.WriteAsync(context, new("player-drop", []),
                async (_, ct) => new Outcome(await drops.DropAsync(actor, slot, count, request.Metadata.Sequence,
                    request.X, request.Y, checked((ushort)request.Slot.Index), ct)
                    .ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
            if (result.Receipt is { } receipt)
            {
                var item = new InventoryItemState(receipt.Item?.ItemUid, request.Slot.Index,
                    receipt.Item?.ToCore() ?? GameInventoryDelivery.CarriedGoldCore(count));
                var notice = new PlayerDropNotification(actor.WireUserId, request.X, request.Y,
                    receipt.Number, item, clock.GetUtcNow());
                var ack = new DropItemResponse(request.Slot.Space, checked((ushort)request.Slot.Index), count);
                if (runs.Find(actor.CharacterId) is { } run && run.RunId == receipt.Run && run.RoomVersion == receipt.RoomVersion)
                {
                    var peers = DungeonPartyRecipients.FindCurrent(parties, sessions, runs, registry, actor, receipt.Run).Where(member => member != actor
                        && run.ReadyParticipants.Contains(member.CharacterId))
                        .Select(member => new GameExplicitMessageTarget(member.ConnectionId, [notice])).ToArray();
                    await outbox.RegisterExplicitAsync(actor.ConnectionId,
                        new GameExplicitMessageDelivery([ack, notice], peers), cancellationToken).ConfigureAwait(false);
                }
                else await outbox.RegisterCmdAsync(actor.ConnectionId, ack, cancellationToken).ConfigureAwait(false);
                return true;
            }
        }
        await outbox.RegisterCmdAsync(command.Dispatch.Connection.ConnectionId,
            new DropItemResponse(command.Input.Slot.Space), cancellationToken).ConfigureAwait(false);
        return false;
    }

    private sealed record Outcome(PlayerDropReceipt? Receipt);

    private static bool TryMap(GameSlot source, out BusinessSlot? slot)
    {
        slot = null;
        if (source.Index == 0) return true;
        try { slot = A21InventoryLayout.ToBusinessSlot(source); return true; }
        catch (InventorySlotMappingException) { return false; }
    }
}
