using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.DomainEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dfo.Server.Application.Quests;

/// <summary>
/// Pure rules for <c>[clear map]</c> quests, including companion-APC survival variants
/// (<c>[sub type] 0</c> with <c>[int data] targetMapId apcId...</c>).
/// </summary>
/// <remarks>
/// A21 <c>OnClearMap</c> (0x00E60843..0x00E6089A) branches on <c>quest+0x1F8 == 0</c>
/// (<c>[sub type] 0</c>) into <c>CheckClearMapWithCompanion</c> (0x00E543C0..0x00E545B0), which
/// verifies that every companion APC in <c>int_data[1..N-1]</c> is alive before sending
/// <c>CMD 0x0021 SET_QUEST_TRIGGER(questId, selector=0, increment=0)</c>. Because A21 clears
/// <c>CAICharacter+0x49D4</c> after room transitions (0x0199F230) and stops reporting companion
/// deaths via <c>CMD 0x0027</c>, server-only map-clear auto-completion cannot know whether the
/// companion survived; companion quests therefore advance through the verified <c>CMD 0x0021</c>
/// report instead of <see cref="QuestMapClearSubscriber"/>.
/// </remarks>
internal static class QuestMapClearRules
{
    public static int? TargetMapOf(QuestDefinition quest) =>
        quest.ObjectiveTypeCode.Trim().Trim('[', ']').Equals("clear map", StringComparison.OrdinalIgnoreCase)
        && quest.ObjectiveArguments.Count >= 1
        && quest.ObjectiveArguments[0] > 0
        && (quest.ObjectiveArguments.Count is 1 or 2
            || quest.ObjectiveSubType == 0 && quest.ObjectiveArguments.Skip(1).All(value => value > 0))
            ? quest.ObjectiveArguments[0]
            : null;

    public static IReadOnlyList<int> CompanionApcIdsOf(QuestDefinition quest) =>
        TargetMapOf(quest) is not null
        && quest.ObjectiveSubType == 0
        && quest.ObjectiveArguments.Count >= 2
        && quest.ObjectiveArguments.Skip(1).All(value => value > 0)
            ? [.. quest.ObjectiveArguments.Skip(1)]
            : [];

    public static bool RequiresCompanionSurvival(QuestDefinition quest) =>
        CompanionApcIdsOf(quest).Count > 0;
}

internal sealed class QuestMapClearRuleService : IQuestMapClearRuleService
{
    public int? TargetMapOf(QuestDefinition quest) => QuestMapClearRules.TargetMapOf(quest);

    public IReadOnlyList<int> CompanionApcIdsOf(QuestDefinition quest) =>
        QuestMapClearRules.CompanionApcIdsOf(quest);

    public bool RequiresCompanionSurvival(QuestDefinition quest) =>
        QuestMapClearRules.RequiresCompanionSurvival(quest);

    public bool Matches(QuestDefinition quest, DungeonMapCleared clear) =>
        (!QuestMapClearRules.RequiresCompanionSurvival(quest) && TargetMapOf(quest) == clear.MapId)
        || quest.ObjectiveSubType == 5 && quest.DungeonClearRequirement is { } target
            && clear.IsBossRoom && target.DungeonId == clear.DungeonId
            && (target.Difficulty < 0 || target.Difficulty == (int)clear.Difficulty)
            && clear.Participants.Select(x => x.CharacterId).Distinct().Count() >= target.MinimumPartyMembers;
}

internal sealed class QuestMapClearSubscriber(ICharacterQuestLogDomainService logs,
    IQuestContentRuleService content, IQuestMapClearRuleService rules, IEventService events)
    : IDomainEventSubscriber<DungeonMapCleared>
{
    public async ValueTask HandleAsync(DomainEventEnvelope<DungeonMapCleared> message, CancellationToken ct)
    {
        var clear = message.Payload;
        foreach (var participant in clear.Participants.DistinctBy(x => x.CharacterId))
        {
            var log = logs.LogOf(participant.AccountId, participant.CharacterId);
            var changed = false;
            foreach (var carried in await log.CarriedAsync(ct).ConfigureAwait(false))
            {
                if (carried.TriggerValue == 0) continue;
                var quest = await content.FindAsync(carried.QuestId, ct).ConfigureAwait(false);
                if (quest is null || quest.Grade == QuestGrade.Crack || !rules.Matches(quest, clear)) continue;
                if (await log.AcceptedAtAsync(carried, ct).ConfigureAwait(false) > clear.ClearedAt) continue;
                changed |= await log.RecordProgressAsync(carried, 0, ct).ConfigureAwait(false);
            }
            if (changed) await events.EnqueueAsync(new QuestProgressChanged(participant.CharacterId), ct).ConfigureAwait(false);
        }
    }
}

internal sealed class QuestProgressNotificationSubscriber(IEventService events) : IDomainEventSubscriber<QuestProgressChanged>
{
    public async ValueTask HandleAsync(DomainEventEnvelope<QuestProgressChanged> message, CancellationToken ct) =>
        _ = await events.ProjectAsync(new NotificationAudience.TheseCharacters([message.Payload.CharacterId]),
            new QuestProgressViewChanged(message.Payload.CharacterId), ct).ConfigureAwait(false);
}

internal static class QuestMapClearRegistration
{
    internal static void AddMapClearQuests(this IServiceCollection services)
    {
        services.TryAddSingleton<IQuestMapClearRuleService, QuestMapClearRuleService>();
        services.AddDomainEvent<DungeonMapCleared>("dungeon.map-cleared", 1);
        services.AddDomainEvent<QuestProgressChanged>("quest.progress-changed", 1);
        services.AddDomainSubscriber<DungeonMapCleared, QuestMapClearSubscriber>("quest.map-clear", DomainEventDeliveryPolicy.Reliable);
        services.AddRuntimeEventSubscriber<InventoryContentsChanged, SeekingQuestProgressDomainService>();
        services.AddDomainSubscriber<DungeonMapCleared, MirrorAradQuestDomainService>("quest.mirror-map-clear", DomainEventDeliveryPolicy.Reliable);
        services.AddDomainSubscriber<QuestProgressChanged, QuestProgressNotificationSubscriber>("quest.progress-notification",
            DomainEventDeliveryPolicy.LiveOnly, x => x.CharacterId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
