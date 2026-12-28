using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.StateSynchronization;

/// <summary>The quest lists a client needs again after quests were cleared without an NPC hand-in.</summary>
internal static class QuestClearanceRefresh
{
    // The clearance is already committed, so a list that cannot be read is dropped and logged.
    public static async ValueTask<IReadOnlyList<IServerNetworkMessage>> ReadAsync(ICharacterQuestLogDomainService questLogs,
        IMirrorAradQuestDomainService mirror, ISelectedCharacterCurrentViewDomainService currentViews,
        ICharacterDomainService characters, IQuestOfferRefreshDomainService offers, ILogger logger,
        SelectedSessionIdentity session, QuestClearCouponResult result, CancellationToken ct)
    {
        var following = new List<IServerNetworkMessage>();
        try
        {
            var log = questLogs.LogOf(session.AccountId, session.CharacterId);
            var cleared = await log.ClearedAsync(ct).ConfigureAwait(false);
            var carried = await log.CarriedAsync(ct).ConfigureAwait(false);
            carried = (await mirror.MergeAsync(session.CharacterId, new(carried), ct).ConfigureAwait(false)).Quests;
            following.AddRange(QuestSynchronizationFrames.FromLog(cleared, carried));
        }
        catch (Exception failure) when (CanDrop(failure))
        {
            logger.LogError(failure, "Quest clearance committed but quest log refresh failed character={CharacterId}",
                session.CharacterId);
        }
        try
        {
            var current = await currentViews.TryLoadAsync(session, ct).ConfigureAwait(false);
            if (current is not null && result.PermanentAttributesChanged)
                following.Add(ExtendedUserStateMessage.FromCurrent(current, result.Inventory.PreparedAt));
            var progression = await characters.Get(session.CharacterId).ProgressAsync(ct).ConfigureAwait(false);
            if (current is not null && progression is not null)
            {
                current = await offers.RefreshAsync(current, session.AccountId, session.CharacterId,
                    progression.Level, ct).ConfigureAwait(false);
                following.Add(new AvailableQuestListMessage(progression.Level, current.World.Content.AvailableQuests));
            }
            else logger.LogWarning("Quest clearance committed but offer projection unavailable character={CharacterId}",
                session.CharacterId);
        }
        catch (Exception failure) when (CanDrop(failure))
        {
            logger.LogError(failure, "Quest clearance committed but offer refresh failed character={CharacterId}",
                session.CharacterId);
        }
        return following;
    }

    private static bool CanDrop(Exception failure) =>
        failure is not OperationCanceledException && !TransactionOutcomeUncertainException.Contains(failure);
}
