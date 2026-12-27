using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Abstractions.Effects;
using System.Buffers.Binary;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.OnlineUsers;
using Dfo.Server.Data.World;
using Microsoft.Extensions.Logging;

using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Dispatching;

namespace Dfo.Server.Protocol.Game.CompoundItem;

public sealed record GameCompoundItemCommand(NetworkDispatchContext Dispatch, CompoundItemRequest Input) : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}
public sealed class GameCompoundItemCommandHandler(ISelectedSessionDomainService sessions, IOnlineUserQueryDomainService users,
    INpcProductionDomainService production,
    IRecipeCraftDomainService recipes, TimeProvider clock, ICommandWorkUnits units, ICommandProjections projections, IGameCommandOutbox outbox,
    ILogger<GameCompoundItemCommandHandler> logger) : ICommandHandler<GameCompoundItemCommand, bool>
{
    public async ValueTask<bool> HandleAsync(CommandExecutionContext context, GameCompoundItemCommand command, CancellationToken ct)
    {
        var request = context.Request ?? throw new InvalidOperationException("Opening requires its explicit request.");
        var message = command.Input;
        var connection = command.Dispatch.Connection.ConnectionId;
        var session = sessions.FindByConnection(connection);
        if (session is null || request is CommandRequestContext.ProtocolEffectRejected || !message.Valid || message.SourceMode > 1
            || message.Count is < 1 or > 1000 || !users.TryGetByConnection(connection, out var user) || user is null)
        { await outbox.RegisterCmdAsync(connection, new CompoundItemResponse(null, 0x11), ct); return false; }
        if (request is not CommandRequestContext.ProtocolEffectSelected selected || selected.Recipient.Session != session)
            throw new InvalidOperationException("Opening requires its originally selected actor.");
        BusinessSlot drawing = default;
        OpeningRejectedException? invalid = null;
        try { if (message.SourceMode == 0) drawing = OpeningWireSlots.FromMain(message.Source); }
        catch (OpeningRejectedException invalidFailure) { invalid = invalidFailure; }
        ActionOutcome action;
        if (invalid is not null) action = new(null, invalid);
        else
        {
            var outcome = await units.WriteResultAsync(context, new("CompoundItem", [selected.Recipient], CommandWorkUnitKind.MainSettlement),
                async (unit, token) =>
                {
                    var footprint = unit.Footprint;
                    try
                    {
                        var at = clock.GetUtcNow();
                        if (message.SourceMode == 1 && await production.TryProduceAsync(session, message.Source,
                            message.Count, at, footprint, token).ConfigureAwait(false) is { } produced)
                            return new ActionOutcome(produced.Craft, null, produced.GoldAfter);
                        var receipt = message.SourceMode == 0
                            ? await recipes.CraftAsync(session, drawing, message.Count, at, footprint, token).ConfigureAwait(false)
                            : await recipes.CraftByProductAsync(session, message.Source, message.Count, at, footprint, token).ConfigureAwait(false);
                        return new ActionOutcome(receipt, null, receipt.GoldAfter);
                    }
                    catch (Exception failure) when (failure is not OperationCanceledException && !TransactionOutcomeUncertainException.Contains(failure))
                    {
                        unit.RequireRollback(failure);
                        return new ActionOutcome(null, failure);
                    }
                }, ct).ConfigureAwait(false);
            action = outcome switch
            {
                CommandWriteResult<ActionOutcome>.Returned returned => returned.Value,
                CommandWriteResult<ActionOutcome>.CommitRolledBack rollback => new ActionOutcome(null, rollback.Cause),
                _ => throw new InvalidOperationException("Opening returned no action outcome."),
            };
        }
        var result = action.Result;
        byte error = 0x11;
        if (action.Failure is { } failure)
        {
            if (failure is OpeningRejectedException rejected)
            {
                logger.LogInformation("Compound rejected: {Reason} {Detail}", rejected.Reason, rejected.Message);
                error = ErrorCode(rejected.Reason);
            }
            else logger.LogError(failure, "Compound transaction failed for {Character}", session.CharacterId);
        }
        if (result is null)
        {
            await outbox.RegisterCmdAsync(connection, new CompoundItemResponse(null, error), ct).ConfigureAwait(false);
            if (action.Failure is OpeningRejectedException
                { Reason: OpeningRejection.ItemMakingLevelTooLow, LevelShortfall: { } levels })
            {
                var category = levels.Category switch
                {
                    0 => "武器", 1 => "布甲", 2 => "皮甲", 3 => "轻甲", 4 => "重甲", 5 => "板甲",
                    6 => "项链", 7 => "手镯", 8 => "戒指", _ => "该类装备"
                };
                var text = $"无法制作。{category}制作最低需要{levels.Minimum}级，当前{levels.Current}级。";
                await outbox.RegisterNotiAsync(connection, new GameServerNoticeMessage(text, GameServerNoticeModes.Dialog), ct)
                    .ConfigureAwait(false);
            }
        }
        else
        {
            logger.LogInformation("Compound committed character={Character} mode={Mode} source={Source} count={Count}",
                session.CharacterId, message.SourceMode, message.Source, message.Count);
            var following = new List<IServerNetworkMessage>();
            if (result.ItemMaking is { } change) following.Add(new ItemMakingPointMessage(change));
            if (result.MaterialsSaved > 0)
                following.Add(new GameServerNoticeMessage($"制作奖励！本次节省 {result.MaterialsSaved} 个材料。", GameServerNoticeModes.ChatLine));
            var completed = new OpeningCompleted(result.Inventory, [new CompoundItemResponse(result)], action.GoldAfter,
                FollowingMessages: following);
            await projections.ProjectAsync(new NotificationAudience.TheseCharacters([session.CharacterId]), completed, ct)
                .ConfigureAwait(false);
        }
        return result is not null;
    }
    private sealed record ActionOutcome(RecipeCraftReceipt? Result, Exception? Failure, int? GoldAfter = null);

    /// <summary>A21 0x0019 failure table (handler D36A30): 0x04 bag full, 0x13 unpurified, 0xD9 unrepaired.</summary>
    /// <remarks>The shared opening code maps a full bag to 0x7E, which this handler shows as the anti-addiction text.</remarks>
    internal static byte ErrorCode(OpeningRejection reason) => reason switch
    {
        OpeningRejection.NoRoom => 0x04,
        OpeningRejection.EquipmentUnpurified => 0x13,
        OpeningRejection.EquipmentUnrepaired => 0xD9,
        _ => OpeningPayloads.Error(reason),
    };
}
