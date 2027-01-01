using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Quests;

internal sealed class ListedQuestClearTicketRuleService(IStackableActionDefinitionSource items,
    IQuestContentRuleService quests, IQuestAvailabilityRuleService availability)
{
    /// <summary>Any item the archive declares as <c>[any quest clear]</c> with a readable quest list.</summary>
    public async ValueTask<bool> SupportsAsync(int itemId, CancellationToken ct) =>
        await items.GetAsync(itemId, ct).ConfigureAwait(false) is
            { Action: "[any quest clear]", IsReadable: true, ListedQuestClear.Count: > 0 };

    public async ValueTask<IReadOnlyList<int>> SelectAsync(
        int itemId, WorldContentSubject subject, DateTimeOffset now, CancellationToken ct)
    {
        if (await items.GetAsync(itemId, ct).ConfigureAwait(false) is not
            { Action: "[any quest clear]", IsReadable: true, ListedQuestClear: { Count: > 0 } questIds } item)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Not a supported listed quest-clear ticket.");
        if (subject.Level < item.MinimumLevel || subject.Level > item.MaximumLevel
            || item.ExpiresAtUnixSeconds != 0 && now.ToUnixTimeSeconds() >= item.ExpiresAtUnixSeconds)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Quest-clear ticket level or expiration limit.");

        var selected = new List<int>();
        foreach (var id in questIds)
        {
            var quest = await quests.FindAsync(id, ct).ConfigureAwait(false);
            if (quest is null || quest.IsStoryBookChapter || item.ListedPolicy == ListedQuestPolicy.SkipPrerequisites && quest.GrantsPermanentAttributes
                || (item.ListedPolicy == ListedQuestPolicy.HellChallenge && (quest.Grade != QuestGrade.Achievement
                || !quest.Rewards.Any(reward => reward.Kind == QuestRewardKind.HellChallenge))))
                throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, $"Invalid quest-clear target {id}.");
            if (!subject.ClearedQuestFlags.ContainsKey(id)
                && (item.ListedPolicy == ListedQuestPolicy.SkipPrerequisites || subject.CarriedQuestIds.Contains(id)
                    || await availability.MeetsRequirementsAsync(quest, subject, ct).ConfigureAwait(false)))
                selected.Add(id);
        }
        // Only the two special policies allow a no-op settlement.
        if (selected.Count == 0 && item.ListedPolicy == ListedQuestPolicy.Normal)
            throw new OpeningRejectedException(OpeningRejection.InvalidChoice, "No listed quest remains for this ticket.");
        return selected;
    }
}
