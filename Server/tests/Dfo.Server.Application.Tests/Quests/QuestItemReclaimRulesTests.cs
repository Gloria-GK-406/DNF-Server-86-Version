using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Quests;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Tests.Quests;

public sealed class QuestItemReclaimRulesTests
{
    private const int QuestTab = 177;
    private const int MaterialTab = 121;
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Given_and_sought_items_leave_the_quest_tab_across_piles()
    {
        var plan = Plan(Quest(1, given: [new(500, 1)], sought: [new(600, 12)]), [],
            Pile(QuestTab, 500, 1), Pile(QuestTab + 1, 600, 7), Pile(QuestTab + 2, 600, 9), Pile(QuestTab + 3, 700, 4));

        Assert.Equal([(QuestTab, 500, 1), (QuestTab + 1, 600, 7), (QuestTab + 2, 600, 9)], plan);
    }

    [Fact]
    public void Materials_the_quest_asked_for_stay_with_the_player()
    {
        Assert.Empty(Plan(Quest(1, sought: [new(3037, 50)]), [], Pile(MaterialTab, 3037, 300)));
    }

    [Fact]
    public void The_largest_demand_of_the_remaining_quests_is_kept()
    {
        var plan = Plan(Quest(1, sought: [new(600, 12)]),
            [Quest(2, sought: [new(600, 5)]), Quest(3, given: [new(600, 8)], sought: [new(600, 3)])],
            Pile(QuestTab, 600, 6), Pile(QuestTab + 1, 600, 6));

        Assert.Equal([(QuestTab, 600, 4)], plan);
    }

    [Fact]
    public void Nothing_is_taken_when_the_remaining_quests_need_every_item()
    {
        Assert.Empty(Plan(Quest(1, sought: [new(600, 12)]), [Quest(2, sought: [new(600, 20)])], Pile(QuestTab, 600, 6)));
    }

    private static (int Slot, int Item, int Count)[] Plan(QuestDefinition ended, QuestDefinition[] others, params ItemReference[] main) =>
        [.. QuestItemReclaimRules.Plan(ended, others, main, Now).Cast<ConsumeFromContainerEffect>()
            .Select(x => (A21InventoryLayout.ToGameSlot(x.Slot).Index, x.ExpectedItemId, x.Count))];

    private static ItemReference Pile(int slot, int item, int count) =>
        TestItemReferences.FromCore(slot, StackableItemCore.Create(2, item, count), ItemWorldClass.Interchangeable);

    private static QuestDefinition Quest(int id, QuestEventItem[]? given = null, SeekingItemRequirement[]? sought = null) =>
        new(id, "", QuestGrade.Epic, null, null, null, null, null, [], "seeking", "", null, null, null, null, null, null, null,
            [], [], [], [], SeekingItems: sought, EventItems: given);
}
