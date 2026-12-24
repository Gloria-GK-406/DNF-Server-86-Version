using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Tests.Inventory;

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

    private sealed class Entries(params ItemCatalogEntry[] entries) : IItemCatalogRuleService
    {
        public ValueTask<IReadOnlyList<ItemCatalogEntry>> CandidatesAsync(ItemCatalogFilter filter, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<ItemCatalogEntry>>(entries);
        public ValueTask<ItemCatalogDefinition> DefinitionAsync(int itemId, CancellationToken ct) =>
            throw new NotSupportedException();
        public ValueTask<ItemCatalogDetails> DetailsAsync(ItemCatalogDefinition definition, CancellationToken ct) =>
            throw new NotSupportedException();
        public ValueTask<string?> ItemNameAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult(entries.FirstOrDefault(entry => entry.ItemId == itemId)?.Name);
    }
}
