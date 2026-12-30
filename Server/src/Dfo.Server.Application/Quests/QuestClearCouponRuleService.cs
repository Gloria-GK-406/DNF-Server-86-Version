using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Application.Characters;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Quests;

/// <summary>Quest catch-up rules for the supported story and side quest coupons.</summary>
internal sealed class QuestClearCouponRuleService(
    IStackableActionDefinitionSource items, IQuestContentRuleService quests) : IQuestClearCouponRuleService
{
    public async ValueTask<IReadOnlyList<int>> SelectAsync(int itemId, byte level, byte job,
        byte growType, int? hardcoreMode, IReadOnlyList<ClearedQuest> cleared, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var item = await items.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (item is not { IsReadable: true, Action: "[quest clear]", ClearGrade: QuestGrade.Epic or QuestGrade.Side })
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Unsupported quest-clear action or coupon.");
        var grade = item.ClearGrade.Value;
        if (grade == QuestGrade.Side && hardcoreMode is not 0)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Side quest coupon requires a non-hardcore character.");
        if (level < Math.Max(1, item.MinimumLevel) || level > item.MaximumLevel
            || item.ExpiresAtUnixSeconds != 0 && now.ToUnixTimeSeconds() >= item.ExpiresAtUnixSeconds)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Coupon level or expiration limit.");
        return Select(await quests.AllAsync(cancellationToken).ConfigureAwait(false), level, job, growType, cleared, grade);
    }

    internal static IReadOnlyList<int> Select(IReadOnlyList<QuestDefinition> definitions,
        byte level, byte job, byte growType, IReadOnlyList<ClearedQuest> cleared, QuestGrade grade = QuestGrade.Epic)
    {
        var completed = cleared.Where(q => q.Mark != 0).Select(q => q.QuestId).ToHashSet();
        var family = CharacterJobFamilies.Resolve(job);
        var side = grade == QuestGrade.Side;
        // Grade tickets catch up all qualifying stages in one pass, including stages with
        // prerequisites inside that grade. Quest logs still handle ordinary acceptance separately.
        // Coupon catch-up keeps the existing conservative rule for all chain-20 entries.
        return definitions.Where(Eligible).Select(q => q.QuestId).Distinct().Order().ToArray();

        bool Eligible(QuestDefinition quest) => quest.QuestId is > 0 and < 30_000
            && !completed.Contains(quest.QuestId)
            && quest.Grade == grade && !quest.IsStoryBookChapter
            && !QuestAvailabilityRuleService.MayBeExpertJobQuest(quest)
            && (!side || !quest.ObjectiveTypeCode.Equals("play only", StringComparison.OrdinalIgnoreCase))
            && quest.RequiredLevel is { Minimum: >= 0 } range && range.Minimum <= level
            // Old offer-level ceilings do not exclude historical stories.
            && range.Maximum >= range.Minimum
            && (quest.JobRestriction is null || quest.JobRestriction.IsValid
                && (quest.JobRestriction.IsExactAll || quest.JobRestriction.JobFamilies.Contains(family)))
            && (quest.TargetCharacterRestriction is null || quest.TargetCharacterRestriction.IsValid
                && quest.TargetCharacterRestriction.JobFamilies.Contains(family))
            && (quest.GrowTypeRequirement is null || quest.GrowTypeRequirement == growType);
    }

}
