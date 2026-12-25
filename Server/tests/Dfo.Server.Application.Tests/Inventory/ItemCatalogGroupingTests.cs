using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Tests.Inventory;

[Trait("Category", "Unit")]
public sealed class ItemCatalogGroupingTests
{
    [Fact]
    public async Task Grouped_search_returns_one_row_per_name_and_all_ids_of_that_name()
    {
        var rules = new Entries(
            new(1, "辅助装备任务完成券", "quest", null, null, null),
            new(2, "辅助装备任务完成券", "quest", null, null, null),
            new(3, "魔法石任务完成券", "quest", null, null, null),
            new(4, "魔法石任务完成券", "quest", null, null, null),
            new(5, "其他物品", "material", null, null, null));
        var catalog = new ItemCatalogDomainService(rules, []);

        var page = await catalog.SearchAsync(new(PageSize: 10, GroupByName: true), null, default);

        Assert.Equal(3, page.Items.Count);
        Assert.Equal([1, 2], page.Items[0].GroupItemIds);
        Assert.Equal([3, 4], page.Items[1].GroupItemIds);
        Assert.Equal([5], page.Items[2].GroupItemIds);
    }

    [Fact]
    public async Task Grouped_pagination_counts_names_not_variants()
    {
        var rules = new Entries(
            new(1, "同名", "quest", null, null, null),
            new(2, "同名", "quest", null, null, null),
            new(3, "另一个", "quest", null, null, null));
        var catalog = new ItemCatalogDomainService(rules, []);

        var first = await catalog.SearchAsync(new(PageSize: 1, GroupByName: true), null, default);
        var second = await catalog.SearchAsync(new(PageSize: 1, Page: 2, GroupByName: true), null, default);

        Assert.Equal(1, Assert.Single(first.Items).ItemId);
        Assert.True(first.HasMore);
        Assert.Equal(3, Assert.Single(second.Items).ItemId);
        Assert.False(second.HasMore);
    }

    [Fact]
    public async Task Grouped_search_keeps_same_name_items_with_distinct_jobs_separate_and_merges_same_job_variants()
    {
        var rules = new Entries(
            new(10095021, "白金徽章 [强拳]", "other", null, 1, 6, Jobs: ["格斗家（男）"]),
            new(10095082, "白金徽章 [强拳]", "other", null, 1, 6, Jobs: ["格斗家（女）"]),
            new(10094879, "白金徽章 [快速拔枪]", "other", null, 1, 6, Jobs: ["神枪手（男）"]),
            new(10094881, "白金徽章 [快速拔枪]", "other", null, 1, 6, Jobs: ["神枪手（男）"]),
            new(10094942, "白金徽章 [快速拔枪]", "other", null, 1, 6, Jobs: ["神枪手（女）"]),
            new(2540029, "白金徽章 [闪电之舞]", "other", null, 1, 6, Jobs: ["格斗家（女）", "格斗家（男）"]),
            new(2540999, "白金徽章 [闪电之舞]", "other", null, 1, 6, Jobs: ["格斗家（男）", "格斗家（女）"]));
        var catalog = new ItemCatalogDomainService(rules, []);

        var page = await catalog.SearchAsync(new(PageSize: 10, GroupByName: true), null, default);

        Assert.Equal(5, page.Items.Count);
        Assert.Equal(10095021, page.Items[0].ItemId);
        Assert.Equal([10095021], page.Items[0].GroupItemIds);
        Assert.Equal(["格斗家（男）"], page.Items[0].Jobs);
        Assert.Equal(10095082, page.Items[1].ItemId);
        Assert.Equal([10095082], page.Items[1].GroupItemIds);
        Assert.Equal(["格斗家（女）"], page.Items[1].Jobs);
        Assert.Equal(10094879, page.Items[2].ItemId);
        Assert.Equal([10094879, 10094881], page.Items[2].GroupItemIds);
        Assert.Equal(["神枪手（男）"], page.Items[2].Jobs);
        Assert.Equal(10094942, page.Items[3].ItemId);
        Assert.Equal([10094942], page.Items[3].GroupItemIds);
        Assert.Equal(["神枪手（女）"], page.Items[3].Jobs);
        Assert.Equal(2540029, page.Items[4].ItemId);
        Assert.Equal([2540029, 2540999], page.Items[4].GroupItemIds);
    }

    [Fact]
    public async Task Grouped_search_keeps_items_without_jobs_apart_from_same_name_items_with_jobs()
    {
        var rules = new Entries(
            new(1, "白金徽章", "other", null, 1, 6),
            new(2, "白金徽章", "other", null, 1, 6, Jobs: ["格斗家（男）"]),
            new(3, "白金徽章", "other", null, 1, 6, Jobs: []));

        var page = await new ItemCatalogDomainService(rules, []).SearchAsync(new(PageSize: 10, GroupByName: true), null, default);

        Assert.Equal(2, page.Items.Count);
        Assert.Equal([1, 3], page.Items[0].GroupItemIds);
        Assert.Equal([2], page.Items[1].GroupItemIds);
    }

    [Fact]
    public async Task Grouped_search_drops_refused_members_before_it_picks_representatives_and_pages()
    {
        var rules = new Entries(
            new(1, "同名", "quest", null, null, null),
            new(2, "同名", "quest", null, null, null),
            new(3, "全部不可发", "quest", null, null, null),
            new(4, "同名", "quest", null, null, null),
            new(5, "另一个", "quest", null, null, null));
        var catalog = new ItemCatalogDomainService(rules, [new Refusing(1, 3)]);

        var first = await catalog.SearchAsync(new(PageSize: 1, GroupByName: true), Refusing.Key, default);
        var second = await catalog.SearchAsync(new(PageSize: 1, Page: 2, GroupByName: true), Refusing.Key, default);

        Assert.Equal([2, 4], Assert.Single(first.Items).GroupItemIds);
        Assert.Equal(2, first.Items[0].ItemId);
        Assert.True(first.HasMore);
        Assert.Equal([5], Assert.Single(second.Items).GroupItemIds);
        Assert.False(second.HasMore);
    }

    [Fact]
    public async Task Item_details_carry_the_judgement_a_grouped_search_rows_by()
    {
        ItemCatalogEntry[] entries =
        [
            new(1, "闪电之舞", "other", null, 1, 6, Jobs: ["格斗家（女）", "格斗家（男）"]),
            new(2, "闪电之舞", "other", null, 1, 6, Jobs: ["格斗家（男）", "格斗家（女）"]),
            new(3, "闪电之舞", "other", null, 1, 6, Jobs: ["格斗家（男）"]),
            new(4, "闪电之舞", "other", null, 1, 6),
            new(5, "闪电之舞", "other", null, 1, 6, Jobs: []),
            new(6, "另一个", "other", null, 1, 6),
        ];
        var catalog = new ItemCatalogDomainService(new Entries(entries), []);

        var page = await catalog.SearchAsync(new(PageSize: 10, GroupByName: true), null, default);
        var keys = new Dictionary<int, string?>();
        foreach (var entry in entries) keys.Add(entry.ItemId, (await catalog.ItemAsync(entry.ItemId, null, default)).GroupKey);

        Assert.DoesNotContain(null, keys.Values);
        Assert.Equal(4, page.Items.Count);
        foreach (var row in page.Items)
            Assert.Equal(row.GroupItemIds, keys.Where(pair => pair.Value == keys[row.ItemId]).Select(pair => pair.Key));
    }

    private sealed class Refusing(params int[] refused) : IItemCatalogSelectionRuleService
    {
        public const string Key = "test";
        public string SelectionKey => Key;
        public bool Allows(ItemCatalogDefinition definition) => !refused.Contains(definition.Entry.ItemId);
    }

    private sealed class Entries(params ItemCatalogEntry[] entries) : IItemCatalogRuleService
    {
        public ValueTask<IReadOnlyList<ItemCatalogEntry>> CandidatesAsync(ItemCatalogFilter filter, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<ItemCatalogEntry>>(entries);
        public ValueTask<ItemCatalogDefinition> DefinitionAsync(int itemId, CancellationToken ct)
        {
            var placement = new ItemPlacement(2, 1000, new(BusinessInventorySpace.Consumable, 0, 47));
            return ValueTask.FromResult(new ItemCatalogDefinition(entries.Single(entry => entry.ItemId == itemId),
                new(itemId, placement, 0, false, [], null, true), placement));
        }
        public ValueTask<ItemCatalogDetails> DetailsAsync(ItemCatalogDefinition definition, CancellationToken ct) =>
            ValueTask.FromResult(new ItemCatalogDetails(definition.Entry, "stackable", false, 0, null, 1000));
        public ValueTask<string?> ItemNameAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult(entries.FirstOrDefault(entry => entry.ItemId == itemId)?.Name);
    }
}
