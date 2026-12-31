using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfStackableActionDefinitionSourceTests
{
    [SkippableFact]
    public async Task Level_boosters_keep_positive_weights_and_do_not_treat_the_range_as_the_award()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var actions = new PvfStackableActionDefinitionSource(provider);
        var blessing = await actions.GetAsync(10002225, default);
        Assert.True(blessing!.IsReadable);
        Assert.Equal(10, blessing.LevelIncrease);
        Assert.Equal(new[] { (1, 25000), (2, 70000), (3, 5000) }, blessing.LevelIncreaseChoices);
        foreach (var id in new[] { 10004106, 10151466, 10099881 })
        {
            var fixedTen = await actions.GetAsync(id, default);
            Assert.True(fixedTen!.IsReadable);
            Assert.Equal((10, 100000), Assert.Single(fixedTen.LevelIncreaseChoices));
        }
        Assert.Equal(90000, (await actions.GetAsync(2683638, default))!.LevelIncreaseChoices.Sum(x => x.Weight));
        Assert.Equal(10, (await actions.GetAsync(10012995, default))!.LevelIncreaseChoices.Count);
        var capped = await actions.GetAsync(10156788, default);
        Assert.NotNull(capped);
        Assert.True(capped.IsReadable);
        Assert.Equal(85, Assert.Single(capped.ActionOperands));
        Assert.Equal(84, capped.MaximumLevel);
        Assert.Equal(Enumerable.Range(1, 10), capped.LevelIncreaseChoices.Select(c => c.Levels).Order());
        Assert.Null(await actions.GetAsync(490003669, default));
    }

    [SkippableFact]
    public async Task Spouse_travel_ticket_has_native_use_rules_and_a_separate_shop_price()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var action = await new PvfStackableActionDefinitionSource(provider).GetAsync(10002915, default);
        Assert.NotNull(action);
        Assert.True(action.IsReadable);
        Assert.Equal(StackableActionDefinition.PartnerTeleportAction, action.Action);
        var shopItem = await new PvfNpcShopDefinitionSource(provider).GetItemAsync(10002915, default);
        Assert.NotNull(shopItem);
        Assert.True(shopItem.IsReadable);
        Assert.Equal(new NpcShopMaterialCost(10002861, 5), Assert.Single(shopItem.Materials));
        var use = await new PvfItemUseRuleDefinitionSource(provider).GetAsync(10002915, default);
        Assert.NotNull(use);
        Assert.True(use.IsReadable);
        Assert.True(use.IsConsumedOnUse);
        Assert.Equal(1000, use.CooldownMilliseconds);
        Assert.Contains(ItemUsePlace.Village, use.Places.Places);
        Assert.Contains(ItemUsePlace.SeriaRoom, use.Places.Places);
    }

    [SkippableFact]
    public async Task Level_up_ticket_exposes_its_level_range_increment_and_hardcore_restriction()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var rule = await new PvfStackableActionDefinitionSource(provider).GetAsync(10006124, default);
        Assert.NotNull(rule);
        Assert.True(rule.IsReadable);
        Assert.Equal("[level up ticket]", rule.Action);
        Assert.Equal(1, rule.MinimumLevel);
        Assert.Equal(85, rule.MaximumLevel);
        Assert.Equal(1, rule.LevelIncrease);
        Assert.True(rule.BlockedInHardcore);
    }

    [SkippableFact]
    public async Task Batch_coupon_has_action_and_level_ceiling_independent_of_item_id()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfStackableActionDefinitionSource(provider);
        var rule = await source.GetAsync(10006007, CancellationToken.None);
        Assert.NotNull(rule);
        Assert.True(rule.IsReadable);
        Assert.Equal("[quest clear]", rule.Action);
        Assert.Equal(0, rule.MinimumLevel);
        var path = PvfListFile.Paths(provider.Archive, "stackable/stackable.lst", prefix: "stackable/")[10006007];
        var script = PvfDocument.Open(provider.Archive, path).AtRoot();
        Assert.Equal(script.Read(PvfField.Int32("[maximum level]")), rule.MaximumLevel);
        Assert.Equal(QuestGrade.Epic, rule.ClearGrade);
        Assert.Same(rule, await source.GetAsync(10006007, CancellationToken.None));
        Assert.Null(await source.GetAsync(int.MaxValue, CancellationToken.None));
    }

    [SkippableFact]
    public async Task Stock_pet_items_and_guild_shop_keep_their_native_roles()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var uses = new PvfItemUseRuleDefinitionSource(provider);
        Assert.True(await uses.GetAsync(24, default) is { IsReadable: true, PetFoodAmount: 30, PetRenameCard: false });
        Assert.True(await uses.GetAsync(25, default) is { IsReadable: true, PetFoodAmount: 0, PetRenameCard: true });
        var shops = new PvfNpcShopDefinitionSource(provider);
        Assert.True(await shops.GetItemAsync(10155510, default) is { IsGuildExtension: true });
    }

    [SkippableFact]
    public async Task Single_quest_coupon_is_a_different_action()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfStackableActionDefinitionSource(provider);
        var rule = await source.GetAsync(10003230, CancellationToken.None);
        Assert.NotNull(rule);
        Assert.Equal("[quest clear coupon]", rule.Action);
    }

    [SkippableFact]
    public async Task Growth_duration_tickets_carry_their_own_weapon_pairs()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfStackableActionDefinitionSource(provider);
        var ticket = await source.GetAsync(490001838, default);
        Assert.NotNull(ticket);
        Assert.True(ticket.IsReadable);
        Assert.Equal("[change growth equipment]", ticket.Action);
        Assert.NotEmpty(ticket.ActionPairs);
        Assert.All(ticket.ActionPairs, pair => Assert.NotEqual(pair.From, pair.To));
        Console.WriteLine(string.Join(" ", ticket.ActionPairs.Take(6)));
        // The cash ticket's last operand is 11 instead of -1 and has no established meaning.
        Assert.False((await source.GetAsync(2683260, default))!.IsReadable);
    }
}
