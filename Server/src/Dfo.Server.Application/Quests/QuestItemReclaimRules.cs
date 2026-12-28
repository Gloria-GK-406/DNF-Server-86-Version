using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Quests;

/// <summary>Which quest-tab items a quest leaves behind when it ends without being handed in.</summary>
/// <remarks>
/// Quests also ask for ordinary materials and throwables (cube fragments 3033-3037, item 6056), which
/// the player may own for other reasons, so only the quest tab is touched.
/// </remarks>
internal static class QuestItemReclaimRules
{
    public static ImmutableArray<DomainEffect> Plan(QuestDefinition ended, IReadOnlyList<QuestDefinition> stillCarried,
        IReadOnlyList<ItemReference> main, DateTimeOffset now)
    {
        var effects = ImmutableArray.CreateBuilder<DomainEffect>();
        foreach (var itemId in ItemsOf(ended).Select(item => item.ItemId).Distinct().Order())
        {
            var piles = main.Where(item => item.ItemId == itemId && item.IsPile && item.Count > 0
                    && item.Snapshot.EquipmentLockId == 0 && !item.Snapshot.Lifetime.IsExpired(now))
                .Select(item => (Item: item, Slot: SlotOf(item)))
                .Where(pile => pile.Slot.Space == BusinessInventorySpace.Quest)
                .OrderBy(pile => pile.Slot.Index).ToArray();
            // Each quest checks the shared pile on its own, so the largest demand covers them all.
            var kept = stillCarried.Select(quest => DemandOf(quest, itemId)).DefaultIfEmpty(0).Max();
            var surplus = piles.Sum(pile => (long)pile.Item.Count) - kept;
            foreach (var (item, slot) in piles)
            {
                if (surplus <= 0) break;
                var taken = (int)Math.Min(surplus, item.Count);
                effects.Add(new ConsumeFromContainerEffect(slot, itemId, taken));
                surplus -= taken;
            }
        }
        return effects.ToImmutable();
    }

    private static IEnumerable<(int ItemId, int Count)> ItemsOf(QuestDefinition quest) =>
        GivenBy(quest).Concat(SoughtBy(quest)).Where(item => item.ItemId > 0);

    private static long DemandOf(QuestDefinition quest, int itemId) => Math.Max(
        GivenBy(quest).Where(item => item.ItemId == itemId).Sum(item => (long)item.Count),
        SoughtBy(quest).Where(item => item.ItemId == itemId).Sum(item => (long)item.Count));

    private static IEnumerable<(int ItemId, int Count)> GivenBy(QuestDefinition quest) =>
        (quest.EventItems ?? []).Select(item => (item.ItemId, item.Count));

    private static IEnumerable<(int ItemId, int Count)> SoughtBy(QuestDefinition quest) =>
        (quest.SeekingItems ?? []).Select(item => (item.ItemId, item.RequiredCount));

    private static BusinessSlot SlotOf(ItemReference item) => item.BusinessSlot
        ?? A21InventoryLayout.ToBusinessSlot(new GameSlot(InventoryContainerType.Main, item.StorageSlotIndex));
}
