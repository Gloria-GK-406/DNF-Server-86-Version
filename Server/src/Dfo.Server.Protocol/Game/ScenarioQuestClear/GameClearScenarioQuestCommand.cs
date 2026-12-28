using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.ScenarioQuestClear;

public sealed record GameClearScenarioQuestCommand(NetworkDispatchContext Dispatch, ClearScenarioQuestRequest Input)
    : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

internal sealed class GameClearScenarioQuestCommandHandler(ISelectedSessionDomainService sessions,
    IScenarioQuestClearDomainService quests, ICommandWorkUnits units, ICommandProjections projections,
    ICharacterQuestLogDomainService questLogs, IMirrorAradQuestDomainService mirror,
    ISelectedCharacterCurrentViewDomainService currentViews, ICharacterDomainService characters,
    IQuestOfferRefreshDomainService offers, TimeProvider clock, ILogger<GameClearScenarioQuestCommandHandler> logger)
    : ICommandHandler<GameClearScenarioQuestCommand, bool>
{
    private sealed record Outcome(QuestClearCouponResult? Cleared, Exception? Failure);

    public async ValueTask<bool> HandleAsync(CommandExecutionContext context, GameClearScenarioQuestCommand command,
        CancellationToken ct)
    {
        var questId = command.Input.QuestId;
        if (context.Request is not CommandRequestContext.ProtocolEffectSelected selected
            || !sessions.IsInWorld(selected.Recipient.Session))
            return false;
        var session = selected.Recipient.Session;

        var written = await units.WriteResultAsync(context,
            new("ClearScenarioQuest", [selected.Recipient], CommandWorkUnitKind.MainSettlement),
            async (unit, token) =>
            {
                try
                {
                    return new Outcome(await quests.ClearAsync(session, int.CreateSaturating(questId),
                        clock.GetUtcNow(), unit.Footprint, token).ConfigureAwait(false), null);
                }
                catch (Exception failure) when (CanRefuse(failure))
                {
                    unit.RequireRollback(failure);
                    return new Outcome(null, failure);
                }
            }, ct).ConfigureAwait(false);
        var outcome = written switch
        {
            CommandWriteResult<Outcome>.Returned returned => returned.Value,
            CommandWriteResult<Outcome>.CommitRolledBack rollback => new Outcome(null, rollback.Cause),
            _ => throw new InvalidOperationException("Scenario quest clearance returned no outcome."),
        };
        if (outcome.Cleared is not { } cleared)
        {
            if (outcome.Failure is OpeningRejectedException refusal)
                logger.LogInformation("Scenario quest clear refused character={CharacterId} quest={QuestId} reason={Reason}: {Detail}",
                    session.CharacterId, questId, refusal.Reason, refusal.Message);
            else
                logger.LogError(outcome.Failure, "Scenario quest clear failed character={CharacterId} quest={QuestId}",
                    session.CharacterId, questId);
            return false;
        }

        logger.LogInformation("Scenario quest cleared character={CharacterId} quest={QuestId}", session.CharacterId, questId);
        var questLists = await QuestClearanceRefresh.ReadAsync(questLogs, mirror, currentViews, characters, offers, logger,
            session, cleared, ct).ConfigureAwait(false);
        await projections.ProjectAsync(new NotificationAudience.TheseSessions([session]),
            new OpeningCompleted(cleared.Inventory, [], FollowingMessages: questLists), ct).ConfigureAwait(false);
        return true;
    }

    private static bool CanRefuse(Exception failure) =>
        failure is not OperationCanceledException && !TransactionOutcomeUncertainException.Contains(failure);
}
