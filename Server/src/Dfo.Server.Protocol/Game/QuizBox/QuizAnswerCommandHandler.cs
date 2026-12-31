using System.Buffers.Binary;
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

namespace Dfo.Server.Protocol.Game.QuizBox;

public sealed class QuizAnswerCommandHandler(ISelectedSessionDomainService sessions, IOnlineUserQueryDomainService users,
    IQuizBoxDomainService boxes, ICommandWorkUnits units, ICommandProjections projections,
    ILogger<QuizAnswerCommandHandler> logger) : ICommandHandler<QuizAnswerCommand, bool>
{
    public async ValueTask<bool> HandleAsync(CommandExecutionContext context, QuizAnswerCommand command, CancellationToken ct)
    {
        var request = context.Request ?? throw new InvalidOperationException("Quiz answer requires its explicit request.");
        var message = command.Request;
        if (message.Data.Length != 24 || GameRequestFreshness.IsStale(message.Metadata)) return false;
        var item = BinaryPrimitives.ReadInt32LittleEndian(message.Data.AsSpan(14));
        var slot = BinaryPrimitives.ReadInt16LittleEndian(message.Data.AsSpan(18));
        var answer = BinaryPrimitives.ReadInt32LittleEndian(message.Data.AsSpan(20));
        var connection = command.Dispatch.Connection.ConnectionId;
        var session = sessions.FindByConnection(connection);
        if (session is null || request is CommandRequestContext.ProtocolEffectRejected || !sessions.IsInWorld(session)
            || !users.TryGetByConnection(connection, out var user) || user is null) return false;
        if (request is not CommandRequestContext.ProtocolEffectSelected selected || selected.Recipient.Session != session)
            throw new InvalidOperationException("Quiz answer requires its originally selected actor.");
        var outcome = await units.WriteResultAsync(context, new("QuizAnswer", [selected.Recipient], CommandWorkUnitKind.MainSettlement),
            async (unit, token) =>
            {
                var footprint = unit.Footprint;
                try
                {
                    return new ActionOutcome(await boxes.AnswerAsync(session, OpeningWireSlots.FromMain(slot), slot, item, answer, footprint, token).ConfigureAwait(false), null);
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
            _ => throw new InvalidOperationException("Quiz answer returned no action outcome."),
        };
        if (action.Result is not { } result)
        {
            if (action.Failure is OpeningRejectedException rejected)
                logger.LogInformation("Quiz rejected character={Character} item={Item} reason={Reason}", session.CharacterId, item, rejected.Message);
            else logger.LogError(action.Failure, "Quiz failed character={Character}", session.CharacterId);
            return false;
        }
        logger.LogInformation("Quiz settled character={Character} item={Item} slot={Slot} correct={Correct} pool={Pool} rewards={Rewards}",
            session.CharacterId, item, slot, result.Correct, result.Pool,
            string.Join(",", result.Receipt.Rewards.Select(r => $"{r.ItemId}x{r.Count}")));
        await projections.ProjectAsync(new NotificationAudience.TheseCharacters([session.CharacterId]),
            new OpeningCompleted(result.Receipt, []), ct).ConfigureAwait(false);
        return true;
    }
    private sealed record ActionOutcome(QuizSettlement? Result, Exception? Failure);
}
