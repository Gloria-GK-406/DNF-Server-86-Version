using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.OnlineUsers;
using Microsoft.Extensions.Logging;

using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Dispatching;

namespace Dfo.Server.Protocol.Game.LotteryOpening;

public sealed record GameLotteryResetCommand(NetworkDispatchContext Dispatch, LotteryResetRequest Input) : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}
public sealed class GameLotteryResetCommandHandler(ISelectedSessionDomainService sessions, IOnlineUserQueryDomainService users,
    ILotteryOpeningDomainService opening, TimeProvider clock, ICommandWorkUnits units, ICommandProjections projections, IGameCommandOutbox outbox,
    ILogger<GameLotteryResetCommandHandler> logger) : ICommandHandler<GameLotteryResetCommand, bool>
{
    public async ValueTask<bool> HandleAsync(CommandExecutionContext context, GameLotteryResetCommand command, CancellationToken ct)
    {
        var request = context.Request ?? throw new InvalidOperationException("Lottery reset requires its explicit request.");
        var message = command.Input;
        var connection = command.Dispatch.Connection.ConnectionId;
        var session = sessions.FindByConnection(connection);
        if (session is null || request is CommandRequestContext.ProtocolEffectRejected || !sessions.IsInWorld(session)
            || !users.TryGetByConnection(connection, out var user) || user is null) return false;
        if (request is not CommandRequestContext.ProtocolEffectSelected selected || selected.Recipient.Session != session)
            throw new InvalidOperationException("Lottery reset requires its originally selected actor.");
        var outcome = await units.WriteResultAsync(context, new("LotteryReset", [selected.Recipient], CommandWorkUnitKind.MainSettlement),
            async (unit, token) =>
            {
                var footprint = unit.Footprint;
                try
                {
                    return new ActionOutcome(await opening.ResetAsync(session, OpeningWireSlots.FromMain(message.Slot), message.ItemId, footprint, token).ConfigureAwait(false), null);
                }
                catch (Exception failure) when (failure is not OperationCanceledException && !TransactionOutcomeUncertainException.Contains(failure))
                {
                    unit.RequireRollback(failure);
                    return new ActionOutcome(null, failure);
                }
            }, ct).ConfigureAwait(false);
        var action = outcome switch
        {
            CommandWriteResult<ActionOutcome>.Returned returned => returned.Value,
            CommandWriteResult<ActionOutcome>.CommitRolledBack rollback => new ActionOutcome(null, rollback.Cause),
            _ => throw new InvalidOperationException("Lottery reset returned no action outcome."),
        };
        if (action.Result is not { } result)
        {
            logger.LogWarning(action.Failure, "Lottery reset refused character={Character} slot={Slot}", session.CharacterId, message.Slot);
            await outbox.RegisterCmdAsync(connection, new LotteryResetResponse(false), ct).ConfigureAwait(false);
            return false;
        }
        logger.LogInformation("Lottery reset character={Character} item={Item} gold={Gold}", session.CharacterId, message.ItemId, result.GoldAfter);
        var receipt = new OpeningInventoryReceipt(session, [], [], [], clock.GetUtcNow());
        await projections.ProjectAsync(new NotificationAudience.TheseCharacters([session.CharacterId]),
            new OpeningCompleted(receipt, [new LotteryResetResponse(true)], result.GoldAfter,
                [new LotteryProgressMessage(result.Progress)]), ct).ConfigureAwait(false);
        return true;
    }
    private sealed record ActionOutcome(LotteryResetResult? Result, Exception? Failure);
}
