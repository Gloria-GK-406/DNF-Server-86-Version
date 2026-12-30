using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Content;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfStackableShopServicesTests
{
    private const int Item = 910001, Product = 920002;

    [SkippableFact]
    public async Task Stock_fixed_kits_keep_all_targets_and_retired_kits_grant_nothing()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfInventoryExpansionDefinitionSource(provider);
        var shop = new PvfCeraShopDefinitionSource(provider);
        var rules = new InventoryExpansionRuleService(source, new PvfStackableActionDefinitionSource(provider));
        int[] cargo = [50, 57, 58, 59, 60, 61, 62, 2660235, 2660236, 10098631, 10098632, 10098633];
        int[] offers = [100063, 100064, 100065, 100066, 100067, 100068, 100069, 101062, 101063, 103662, 103663, 103664];
        for (var n = 0; n < cargo.Length; n++)
            await Kit(cargo[n], InventoryExpansionKind.PersonalCargo, 24 + n * 16, offers[n]);
        await Kit(110, InventoryExpansionKind.PersonalCargo, 40);
        await Kit(68, InventoryExpansionKind.PersonalCargo, 72);
        await Kit(2660296, InventoryExpansionKind.Main, 8, 101098);
        await Kit(2660297, InventoryExpansionKind.Main, 16, 102046);
        await Kit(2683675, InventoryExpansionKind.Main, 24, 102531);
        for (var n = 1; n <= 15; n++)
            await Kit(2683900 + n, InventoryExpansionKind.Avatar, n * 7, 102643 + n);

        foreach (var id in Enumerable.Range(10000659, 10))
        {
            Assert.Equal(CeraShopItemKind.Service, (await shop.GetItemAsync(id, default))?.Kind);
            Assert.Null(await rules.ItemAsync(id, 8, default));
        }
        Assert.Null(await rules.ItemAsync(490001778, 8, default));

        async Task Kit(int id, InventoryExpansionKind kind, int target, int? product = null)
        {
            var expected = new InventoryExpansionGrant(kind, target);
            Assert.Equal(expected, await source.ItemAsync(id, default));
            Assert.Equal(CeraShopItemKind.Service, (await shop.GetItemAsync(id, default))?.Kind);
            if (product is not { } offer)
            {
                Assert.Null(await source.ProductAsync(Product, id, default));
                return;
            }
            var row = await shop.GetProductAsync(offer, default);
            Assert.NotNull(row);
            Assert.Equal(id, row.ItemId);
            Assert.True(row is { IsService: true, Category: "[item]", Count: 1, Price.Period: 0,
                Premium: null, Diagnostics.IsEmpty: true });
            Assert.Equal(expected, await source.ProductAsync(offer, id, default));
        }
    }

    [SkippableTheory]
    [InlineData(100494, 821)]
    [InlineData(103660, 2660239)]
    [InlineData(100902, 2682290)]
    public async Task Stock_client_services_remain_single_premium_offers(int product, int item)
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var shop = new PvfCeraShopDefinitionSource(provider);
        var offer = await shop.GetProductAsync(product, default);
        Assert.NotNull(offer);
        Assert.Empty(offer.Diagnostics);
        Assert.Equal((item, true, 1, "[premium]"), (offer.ItemId, offer.IsService, offer.Count, offer.Category));
        Assert.True(offer is { Price.Period: 0, Premium: null });
        Assert.Equal(item == 821, offer.NotStackableBuy);
        if (item == 2682290)
            Assert.True(await new PvfItemUseRuleDefinitionSource(provider).GetAsync(item, default)
                is { IsReadable: true, MinimumLevel: 30, Action: null });
    }

    [Theory]
    [InlineData(1, 56, InventoryExpansionKind.PersonalCargo)]
    [InlineData(2, 24, InventoryExpansionKind.Main)]
    public async Task New_kit_is_an_inventory_target_not_a_client_direct_purchase(int kind, int target,
        InventoryExpansionKind expected)
    {
        using var file = new Fixture(s => s.Tag("[server expansion]").Int(kind).Int(target));
        var grant = new InventoryExpansionGrant(expected, target);
        Assert.Equal(grant, await file.Source.ItemAsync(Item, default));
        Assert.Equal(grant, await file.Rules.ItemAsync(Item, 8, default));
        Assert.Null(await file.Source.ProductAsync(Product, Item, default));
        Assert.True(await file.Shop.GetProductAsync(Product, default) is { IsService: true });
        Assert.True(await new ServiceItemRewardRuleService(file.Source).GrantsAsItemAsync(Item, default));
    }

    [Theory]
    [InlineData("[upgrade cargo]", 1, 72, 8, InventoryExpansionKind.PersonalCargo)]
    [InlineData("[upgrade inventory]", 2, 16, 8, InventoryExpansionKind.Main)]
    public async Task A_matching_client_action_routes_the_fixed_target_without_a_second_step(string action,
        int kind, int target, int current, InventoryExpansionKind expected)
    {
        using var file = new Fixture(s => s.Tag("[action type]").Quoted(action).Tag("[/action type]")
            .Tag("[action usable place]").Quoted("[village]").Quoted("[seria room]").Tag("[/action usable place]")
            .Tag("[server expansion]").Int(kind).Int(target));
        var grant = new InventoryExpansionGrant(expected, target);
        Assert.Equal(grant, await file.Rules.ItemAsync(Item, current, default));
        var account = await file.Source.AccountCargoAsync(default);
        Assert.True(file.Rules.CanUpgrade(grant, current, account, purchase: false));
        Assert.False(file.Rules.CanUpgrade(grant, target, account, purchase: false));
        Assert.Null(await file.Source.ProductAsync(Product, Item, default));
        Assert.Null(await file.Actions.GetAsync(Item, default));
    }

    [Theory]
    [InlineData(50, 24)]
    [InlineData(2660297, 16)]
    [InlineData(2683909, 63)]
    public async Task Client_bound_kits_keep_their_targets_across_paths_and_reject_overrides(int item, int target)
    {
        using var file = new Fixture(_ => { }, item: item);
        Assert.Equal(target, (await file.Source.ProductAsync(Product, item, default))?.Parameter);
        Assert.True(await file.Shop.GetProductAsync(Product, default) is { IsService: true, Diagnostics.IsEmpty: true });

        using var mixed = new Fixture(s => s.Tag("[server expansion]").Int(1).Int(200), item: item);
        Assert.Null(await mixed.Source.ProductAsync(Product, item, default));
        Assert.Null(await mixed.Rules.ItemAsync(item, 8, default));
        Assert.Contains((await mixed.Shop.GetProductAsync(Product, default))!.Diagnostics, e => e.Code == "InvalidShopService");

        using var action = new Fixture(s => s.Tag("[action type]").Quoted("[upgrade cargo]"), item: item);
        Assert.Null(await action.Rules.ItemAsync(item, 8, default));
        Assert.Null(await action.Source.ProductAsync(Product, item, default));
    }

    [Theory]
    [InlineData(821)]
    [InlineData(2660239)]
    [InlineData(2682290)]
    public async Task Client_premium_templates_are_independent_of_product_number_and_cannot_be_repurposed(int item)
    {
        using var file = new Fixture(_ => { }, item: item, premium: true, level: item == 2682290 ? 30 : 1);
        var offer = await file.Shop.GetProductAsync(Product, default);
        Assert.True(offer is { IsService: true, Diagnostics.IsEmpty: true, ProductId: Product });
        Assert.Null(await file.Source.ItemAsync(item, default));
        Assert.Null(await file.Source.ProductAsync(Product, item, default));
        using var mixed = new Fixture(s => s.Tag("[server expansion]").Int(2).Int(8), item: item, premium: true);
        Assert.Contains((await mixed.Shop.GetProductAsync(Product, default))!.Diagnostics, e => e.Code == "InvalidShopService");
        Assert.Null(await mixed.Rules.ItemAsync(item, 0, default));
        using var badType = new Fixture(_ => { }, item: item, premium: true, type: "[material]");
        Assert.Contains((await badType.Shop.GetProductAsync(Product, default))!.Diagnostics, e => e.Code == "InvalidShopService");
    }

    [Fact]
    public async Task Native_account_product_reference_is_sufficient_and_conflicts_are_refused()
    {
        using var native = new Fixture(_ => { }, accountTier: true);
        Assert.True(await native.Shop.GetItemAsync(Item, default) is { Kind: CeraShopItemKind.Service });
        Assert.True(await native.Shop.GetProductAsync(Product, default) is { IsService: true, Diagnostics.IsEmpty: true });
        Assert.Equal(new InventoryExpansionGrant(InventoryExpansionKind.AccountCargo, 8, Product),
            await native.Source.ProductAsync(Product, Item, default));
        Assert.Null(await native.Source.ItemAsync(Item, default));

        using var mixed = new Fixture(s => s.Tag("[server expansion]").Int(1).Int(24), accountTier: true);
        Assert.Null(await mixed.Source.ProductAsync(Product, Item, default));
        Assert.Contains((await mixed.Shop.GetProductAsync(Product, default))!.Diagnostics, e => e.Code == "InvalidShopService");
    }

    [Fact]
    public async Task Old_exclusion_does_not_follow_the_number_and_disabled_actions_cannot_advance()
    {
        using var moved = new Fixture(s => s.Tag("[action type]").Quoted("[upgrade cargo]"), item: 490001778);
        Assert.Equal(new InventoryExpansionGrant(InventoryExpansionKind.PersonalCargo, 40),
            await moved.Rules.ItemAsync(490001778, 24, default));
        using var disabled = new Fixture(s => s.Tag("[action type]").Quoted("[upgrade cargo]")
            .Tag("[server expansion]").Int(0).Int(0));
        Assert.Null(await disabled.Rules.ItemAsync(Item, 24, default));
        Assert.Null(await disabled.Source.ProductAsync(Product, Item, default));
    }

    [Fact]
    public async Task A_retired_upgrade_action_does_not_resume_just_because_its_script_was_repacked()
    {
        const string path = "chn_490001778.stk";
        using var retired = new Fixture(s => s.Tag("[action type]").Quoted("[upgrade cargo]"), path: path);
        Assert.Null(await retired.Rules.ItemAsync(Item, 24, default));
        Assert.Contains((await retired.Shop.GetItemAsync(Item, default))!.Diagnostics, d => d.Code == "InvalidServerDeclaration");
        using var active = new Fixture(s => s.Tag("[action type]").Quoted("[upgrade cargo]").Tag("[server no defaults]"), path: path);
        Assert.Equal(new InventoryExpansionGrant(InventoryExpansionKind.PersonalCargo, 40),
            await active.Rules.ItemAsync(Item, 24, default));
    }

    [Fact]
    public async Task Explicit_declarations_override_stock_defaults_and_nested_tags_do_not_grant()
    {
        using var changed = new Fixture(s => s.Tag("[server expansion]").Int(2).Int(16), path: "cash/safe_upgradekitsilver.stk");
        Assert.Equal(new InventoryExpansionGrant(InventoryExpansionKind.Main, 16), await changed.Source.ItemAsync(Item, default));
        using var invalid = new Fixture(s => s.Tag("[server expansion]").Int(1).Int(16), path: "cash/safe_upgradekitsilver.stk");
        Assert.Null(await invalid.Rules.ItemAsync(Item, 8, default));
        using var nested = new Fixture(s => s.Tag("[other]").Tag("[server expansion]").Int(2).Int(8).Tag("[/other]"));
        Assert.Null(await nested.Source.ItemAsync(Item, default));
        Assert.False((await nested.Shop.GetProductAsync(Product, default))!.IsService);
    }

    [Theory]
    [InlineData("cash/safe_upgradekit.stk")]
    [InlineData("cash/safe_upgradekit_custom.stk")]
    [InlineData("cash/character_slotkit.stk")]
    [InlineData("cash/chn_character_rename.stk")]
    [InlineData("cash/chn_account_cargo/account_cargo1.stk")]
    public async Task Familiar_paths_and_the_old_product_number_do_not_make_unrelated_items_services(string path)
    {
        using var file = new Fixture(_ => { }, path: path, product: 100902);
        Assert.False((await file.Shop.GetProductAsync(100902, default))!.IsService);
        Assert.Null(await file.Source.ItemAsync(Item, default));
    }

    [Theory]
    [InlineData("legacy-track")]
    [InlineData("off-step")]
    [InlineData("over-limit")]
    [InlineData("no-kind")]
    [InlineData("avatar")]
    [InlineData("string")]
    [InlineData("extra")]
    [InlineData("duplicate")]
    [InlineData("mixed")]
    [InlineData("action")]
    [InlineData("extra-operand")]
    [InlineData("repeated-action")]
    [InlineData("wrong-place")]
    [InlineData("native-cost")]
    [InlineData("wrong-type")]
    [InlineData("wrong-subtype")]
    [InlineData("native-effect")]
    [InlineData("restricted-level")]
    public async Task Malformed_or_conflicting_declarations_do_not_fall_through_to_sale_or_native_upgrade(string defect)
    {
        using var file = new Fixture(s =>
        {
            switch (defect)
            {
                case "legacy-track": s.Tag("[server expansion]").Int(1).Int(16); break;
                case "off-step": s.Tag("[server expansion]").Int(1).Int(32); break;
                case "over-limit": s.Tag("[server expansion]").Int(2).Int(32); break;
                case "no-kind": s.Tag("[server expansion]").Int(0).Int(24); break;
                case "avatar": s.Tag("[server expansion]").Int(3).Int(7); break;
                case "string": s.Tag("[server expansion]").Int(1).Quoted("24"); break;
                case "extra": s.Tag("[server expansion]").Int(1).Int(24).Int(0); break;
                case "duplicate": s.Tag("[server expansion]").Int(2).Int(8).Tag("[server expansion]").Int(2).Int(8); break;
                case "mixed": s.Tag("[server skill points]").Int(1).Int(0).Tag("[server expansion]").Int(2).Int(8); break;
                case "action": s.Tag("[action type]").Quoted("[upgrade inventory]").Tag("[server expansion]").Int(1).Int(40); break;
                case "extra-operand": s.Tag("[action type]").Quoted("[upgrade cargo]").Int(1)
                    .Tag("[server expansion]").Int(1).Int(40); break;
                case "repeated-action": s.Tag("[action type]").Quoted("[upgrade cargo]").Tag("[action type]")
                    .Quoted("[upgrade cargo]").Tag("[server expansion]").Int(1).Int(40); break;
                case "wrong-place": s.Tag("[action type]").Quoted("[upgrade cargo]").Tag("[action usable place]")
                    .Quoted("[dungeon]").Tag("[server expansion]").Int(1).Int(40); break;
                case "native-cost": s.Tag("[action type]").Quoted("[upgrade cargo]").Tag("[consume item]")
                    .Int(7).Int(1).Tag("[server expansion]").Int(1).Int(40); break;
                case "native-effect": s.Tag("[consume item]").Int(9).Int(1).Tag("[server expansion]").Int(1).Int(40); break;
                default: s.Tag("[server expansion]").Int(1).Int(40); break;
            }
        }, type: defect == "wrong-type" ? "[material]" : "[etc]", subtype: defect == "wrong-subtype" ? 1 : 0,
            level: defect == "restricted-level" ? 2 : 1);
        Assert.Null(await file.Source.ProductAsync(Product, Item, default));
        Assert.Null(await file.Rules.ItemAsync(Item, 8, default));
        var offer = await file.Shop.GetProductAsync(Product, default);
        Assert.NotNull(offer);
        Assert.Contains(offer.Diagnostics, e => e.Code == "InvalidShopService");
        Assert.True(await file.Uses.GetAsync(Item, default) is { IsReadable: false });
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string filename = Path.Combine(Path.GetTempPath(), $"pvf-shop-services-{Guid.NewGuid():N}.pvf");
        private readonly PvfArchiveProvider provider;
        internal PvfCeraShopDefinitionSource Shop { get; }
        internal PvfInventoryExpansionDefinitionSource Source { get; }
        internal InventoryExpansionRuleService Rules { get; }
        internal PvfStackableActionDefinitionSource Actions { get; }
        internal PvfItemUseRuleDefinitionSource Uses { get; }

        internal Fixture(Action<PvfArchiveBuilder.ScriptWriter> write, int item = Item, int product = Product,
            string path = "other.stk", bool premium = false, bool accountTier = false, string type = "[etc]",
            int subtype = 0, int level = 1)
        {
            var builder = new PvfArchiveBuilder();
            builder.AddScript("stackable", "stackable.lst").Int(item).Quoted(path).End();
            builder.AddScript("equipment", "equipment.lst").Int(9).Quoted("unused.equ").End();
            builder.AddScript("creature", "creature.lst").Int(7).Quoted("unused.cre").End();
            builder.AddScript("etc", "premiumlist_new.etc").Tag("[type]").Int(1).End();
            builder.AddScript("etc", "accountcargo.etc").Tag("[required level]").Int(60)
                .Tag("[upgrade info]").Int(8).Int(10000000).Int(-1).Int(0).Int(100000).Int(accountTier ? product : -1).End();
            builder.AddScript("etc", "cerashop.etc").Tag(premium ? "[premium]" : "[item]")
                .Int(product).Int(item).Int(1).Int(0).Int(0).Int(100).Quoted("one").Int(0).Int(0).End();
            var fullPath = "stackable/" + path;
            var split = fullPath.LastIndexOf('/');
            var script = builder.AddScript(fullPath[..split], fullPath[(split + 1)..])
                .Tag("[stackable type]").Quoted(type).Int(subtype);
            if (level != 0) script.Tag("[minimum level]").Int(level);
            write(script);
            script.End();
            File.WriteAllBytes(filename, builder.Build());
            provider = new(new PvfContentOptions { ArchivePath = filename });
            Shop = new(provider);
            Source = new(provider);
            Actions = new(provider);
            Rules = new(Source, Actions);
            Uses = new(provider);
        }

        public void Dispose()
        {
            provider.Dispose();
            File.Delete(filename);
        }
    }
}
