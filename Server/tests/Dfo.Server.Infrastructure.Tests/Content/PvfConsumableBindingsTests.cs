using Dfo.Pvf.Schema;
using Dfo.Pvf.Tests.Support;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Content;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

[Trait("Category", "Unit")]
public sealed class PvfConsumableBindingsTests
{
    [Fact]
    public async Task Changed_stock_path_or_number_has_no_implicit_grant_and_an_explicit_alias_works()
    {
        using var file = new Fixture();
        file.Add(42, "[waste]", path: "cash/coin_general.stk").End();
        file.Add(3, "[etc]", path: "book_skill1.stk").End();
        file.Add(9301, "[waste]").Tag("[server revive coin]").Int(1).End();
        file.Add(9302, "[etc]").Tag("[server skill reset]").End();
        file.Add(9303, "[waste]").Tag("[server revive coin]").Int(0).End();
        file.Add(9304, "[waste]").Tag("[hp recovery]").Int(30).Tag("[server revive coin]").End();
        file.Add(9305, "[etc]").Tag("[server no defaults]").Tag("[server skill reset]").End();
        file.Add(9306, "[etc]").Tag("[server skill reset]").Tag("[server misspelled]").End();
        var source = new PvfItemUseRuleDefinitionSource(file.Open());
        Assert.False((await source.GetAsync(42, default))!.GrantsReviveCoin);
        var water = await source.GetAsync(3, default);
        Assert.False(water!.ResetsSkills);
        Assert.Null(water.SkillPoints);
        Assert.True(await source.GetAsync(9301, default) is { IsReadable: true, GrantsReviveCoin: true });
        Assert.True(await source.GetAsync(9302, default) is { IsReadable: true, ResetsSkills: true });
        Assert.False((await source.GetAsync(9303, default))!.GrantsReviveCoin);
        Assert.False((await source.GetAsync(9304, default))!.IsReadable);
        Assert.True(await source.GetAsync(9305, default) is { IsReadable: true, ResetsSkills: true });
        Assert.False((await source.GetAsync(9306, default))!.IsReadable);
        var rewards = new PvfPackageOpeningDefinitionSource(file.Provider,
            new PvfCeraShopDefinitionSource(file.Provider), new PvfItemPlacementDefinitionSource(file.Provider));
        Assert.True(await rewards.GetRewardAsync(9301, default) is { ItemId: 1, Placement.Destination.Space: BusinessInventorySpace.VirtualResource });
        Assert.True(await rewards.GetRewardAsync(1, default) is { ItemId: 1, Placement.Destination.Space: BusinessInventorySpace.VirtualResource });
        Assert.NotEqual(1, (await rewards.GetRewardAsync(42, default))?.ItemId);
        Assert.NotEqual(1, (await rewards.GetRewardAsync(9304, default))?.ItemId);
    }

    [Theory]
    [InlineData("[active status recovery]")]
    [InlineData("[appendage group]")]
    [InlineData("[hp recovery]")]
    [InlineData("[passive object in stackable]")]
    public async Task A_dedicated_voucher_cannot_also_apply_a_local_potion_effect(string extra)
    {
        using var file = new Fixture();
        file.Add(9416, "[etc]", 8).Tag(extra).Int(10).Tag("[server skill points]").Int(5).Int(0).End();
        file.Add(9417, "[etc]").Tag("[increase status type]").Quoted("[expUpByPercent]").Int(7)
            .Tag(extra).Int(10).Tag("[server level experience percent]").End();
        file.Add(9418, "[expert town potion]").Tag("[stat change duration]").Int(30000).Quoted("myself")
            .Tag("[effect maintenance]").Int(1).Int(1).Int(1).Int(0)
            .Tag(extra).Int(10).Tag("[server reinforcement bonus]").Int(300).Int(0).End();
        file.Add(9419, "[waste]").Tag("[stat change duration]").Int(30000).Quoted("myself")
            .Tag(extra).Int(10).Tag("[server prevent weakness]").End();
        file.Add(2600479, "[expert town potion]").Tag("[monstercard bind]").Int(1)
            .Tag(extra).Int(10).Tag("[server card compound]").End();
        var use = new PvfItemUseRuleDefinitionSource(file.Open());
        foreach (var id in new[] { 9416, 9417, 9418, 9419, 2600479 })
            Assert.False((await use.GetAsync(id, default))!.IsReadable, $"Item {id} with {extra} was accepted.");
        var experience = new PvfExperienceItemDefinitionSource(file.Provider, file.Options);
        Assert.False(await experience.GetAsync(9417, default) is { IsReadable: true });
        var binders = new PvfEquipmentEnchantContentSource(file.Provider);
        Assert.Null(await binders.GetBinderTypeAsync(2600479, default));
    }

    [Fact]
    public async Task Native_percentage_requires_opt_in_only_for_the_ambiguous_action()
    {
        using var file = new Fixture();
        file.Add(10093359, "[etc]").Tag("[increase status type]").Quoted("[expUpByPercent]").Int(1).End();
        file.Add(9412, "[etc]").Tag("[increase status type]").Quoted("[expUpByPercent]").Int(7)
            .Tag("[server level experience percent]").End();
        file.Add(9413, "[etc]").Tag("[increase status type]").Quoted("[expUpByPercent]").Int(101)
            .Tag("[server level experience percent]").End();
        file.Add(9414, "[etc]").Tag("[increase status type]").Quoted("[expPercentUp]").Int(2).End();
        file.Add(9415, "[etc]").Tag("[increase status type]").Quoted("[expUpByPercent]").Int(1)
            .Tag("[server level experience percent]").Int(0).End();
        var source = new PvfExperienceItemDefinitionSource(file.Open(), file.Options);
        Assert.Null(await source.GetAsync(10093359, default));
        Assert.True(await source.GetAsync(9412, default) is { IsReadable: true, Value: 7, GrantKind: ExperienceItemGrantKind.PercentOfCurrentLevel });
        Assert.False((await source.GetAsync(9413, default))!.IsReadable);
        Assert.True(await source.GetAsync(9414, default) is { IsReadable: true, Value: 2 });
        Assert.Null(await source.GetAsync(9415, default));
    }

    [Theory]
    [InlineData("valid", 4560)]
    [InlineData("missing", 0)]
    [InlineData("duplicate", 0)]
    [InlineData("bad", 0)]
    [InlineData("overflow", 0)]
    [InlineData("unclosed", 0)]
    [InlineData("competing", 0)]
    public async Task Reinforcement_uses_only_the_A21_alchemist_rows_and_never_repairs_invalid_input(
        string mode, int expected)
    {
        using var file = new Fixture();
        foreach (var id in new[] { 2600025, 10007343, 9920, 9921 })
        {
            var item = file.Add(id, "[expert town potion]").Tag("[stat change duration]").Int(30000).Quoted("myself")
                .Tag("[effect maintenance]").Int(1).Int(1).Int(1).Int(0);
            if (id == 9921 || id == 2600025 && mode == "competing") item.Tag("[server reinforcement bonus]").Int(300).Int(0);
            item.End();
        }
        file.Builder.AddScript("character", "expertjob.lst").Int(2).Quoted("potions.exj").End();
        var rows = file.Builder.AddScript("character", "potions.exj").Tag("[potion info]")
            .Int(9920).Int(200).Int(10007343).Int(990);
        if (mode != "missing") rows.Int(2600025).Int(mode == "overflow" ? int.MaxValue : 456);
        if (mode == "duplicate") rows.Int(2600025).Int(456);
        if (mode == "bad") rows.Int(22);
        if (mode != "unclosed") rows.Tag("[/potion info]");
        rows.End();
        var source = new PvfItemUseRuleDefinitionSource(file.Open());
        var potion = await source.GetAsync(2600025, default);
        Assert.Equal(expected, potion!.ReinforcementPotion?.SuccessUnits ?? 0);
        Assert.Equal(expected > 0, potion.IsReadable);
        if (mode is not ("bad" or "unclosed"))
            Assert.True((await source.GetAsync(10007343, default))?.ReinforcementPotion is { SuccessUnits: 9900, IsCrystal: true });
        Assert.Null((await source.GetAsync(9920, default))!.ReinforcementPotion);
        Assert.True((await source.GetAsync(9921, default))?.ReinforcementPotion is { SuccessUnits: 300, IsCrystal: false });
    }

    [Theory]
    [InlineData("valid", true)]
    [InlineData("missing", false)]
    [InlineData("duplicate", false)]
    [InlineData("negative", false)]
    [InlineData("wrong-type", false)]
    [InlineData("other-target", false)]
    [InlineData("unclosed", false)]
    [InlineData("conflict", false)]
    public async Task Stamina_has_both_a_builtin_and_an_independent_native_list(string mode, bool valid)
    {
        using var file = new Fixture();
        foreach (var id in new[] { 490003164, 490700369, 9900, 9901 })
        {
            var script = file.Add(id, id == 490700369 ? "[unlimited waste]" : "[waste]")
                .Tag("[stat change duration]").Int(900000).Quoted(mode == "other-target" && id == 9900 ? "party" : "myself");
            if (mode == "conflict" && id == 9900) script.Tag("[server client effect]");
            script.End();
        }
        if (mode != "missing")
        {
            var rows = file.Builder.AddScript("etc", "staminapotionlist_chn.etc").Tag("[stamina potion]").Int(9900);
            if (mode == "duplicate") rows.Int(9900);
            if (mode == "negative") rows.Int(-1);
            if (mode == "wrong-type") rows.Quoted("9901");
            if (mode != "unclosed") rows.Tag("[/stamina potion]");
            rows.End();
        }
        var source = new PvfItemUseRuleDefinitionSource(file.Open());
        Assert.True((await source.GetAsync(490003164, default))!.PreventsWeakness);
        Assert.False((await source.GetAsync(490700369, default))!.PreventsWeakness);
        Assert.Equal(valid, (await source.GetAsync(9900, default))!.PreventsWeakness);
        Assert.False((await source.GetAsync(9901, default))!.PreventsWeakness);
    }

    [Theory]
    [InlineData("valid", 9303, true)]
    [InlineData("missing", 9303, false)]
    [InlineData("duplicate", 9303, false)]
    [InlineData("duplicate-offer", 9303, false)]
    [InlineData("duplicate-product", 9303, false)]
    [InlineData("bad-count", 9303, false)]
    [InlineData("material", 9303, false)]
    [InlineData("service", 821, false)]
    [InlineData("drill", 2749124, false)]
    [InlineData("action", 9303, false)]
    [InlineData("other-policy", 9303, false)]
    public void Guild_rename_binds_a_unique_auxiliary_product_to_a_defined_voucher(string mode, int id, bool valid)
    {
        using var file = new Fixture();
        file.Add(490001375, "[etc]").End(); // Old definition remains, only the configured ID can qualify.
        if (mode != "missing")
        {
            var item = file.Add(id, mode == "material" ? "[material]" : "[etc]");
            if (mode == "action") item.Tag("[action type]").Quoted("[upgrade cargo]");
            if (mode == "other-policy") item.Tag("[server skill reset]");
            item.End();
        }
        if (mode == "duplicate") file.Add(id, "[etc]", path: "second.stk").End();
        var guild = file.Builder.AddScript("etc", "(r)guild.etc").Tag("[guild contents list]")
            .Int(20).Int(1).Int(0).Int(0).Int(0).Int(0).Int(0).Int(0).Quoted("")
            .Tag("[/guild contents list]").Tag("[additional guild contents list]");
        void Offer(int product) => guild.Int(product).Int(20).Int(-1).Int(0).Int(0).Int(id).Int(0)
            .Int(7839).Quoted("").Int(mode == "bad-count" ? 2 : 1);
        Offer(mode == "duplicate-product" ? 20 : 37);
        if (mode == "duplicate-offer") Offer(38);
        guild.Tag("[/additional guild contents list]").End();
        var catalog = new PvfGuildEconomySource(file.Open()).ReadContentCatalog();
        Assert.NotNull(catalog);
        if (valid) Assert.True(catalog.GoldRename is { ProductId: 37, VoucherItemId: 9303, GoldCost: 7839 });
        else Assert.Null(catalog.GoldRename);
    }

    [Fact]
    public async Task A21_fallback_actions_need_a_client_entry_and_a_matching_script()
    {
        using var file = new Fixture();
        file.Add(15, "[etc]").End();
        file.Add(897, "[etc]").Tag("[action type]").Quoted("[upgrade cargo]").End();
        file.Add(2749124, "[etc]").End();
        file.Add(10005065, "[etc]", 1).End();
        file.Add(2683241, "[etc]").End();
        file.Add(2683804, "[etc]").End();
        file.Add(25, "[creature]", 1).End();
        file.Add(9701, "[etc]").End();
        file.Add(9702, "[etc]").Tag("[server equipment socket]").End();
        file.Add(9703, "[etc]").Tag("[server creature seal]").End();
        file.Add(9704, "[creature]", 1).Tag("[server pet rename]").End();
        file.Add(9705, "[gold kaleido box]").End();
        file.Add(9706, "[etc]").Tag("[action type]").Quoted("[add avatar socket]").End();
        var quality = new PvfEquipmentQualityDefinitionSource(file.Open());
        var sockets = new PvfItemSocketDefinitionSource(file.Provider);
        var creatures = new PvfCreatureCapsuleDefinitionSource(file.Provider);
        var use = new PvfItemUseRuleDefinitionSource(file.Provider);
        Assert.True(await quality.FindAsync(15, default) is { Highest: false });
        Assert.Null(await quality.FindAsync(897, default));
        Assert.Null(await quality.FindAsync(9701, default));
        Assert.True(await quality.FindAsync(9705, default) is { Highest: true });
        Assert.True(await sockets.DrillAsync(2749124, default) is { Avatar: false });
        Assert.Null(await sockets.DrillAsync(10005065, default));
        Assert.Null(await sockets.DrillAsync(9702, default));
        Assert.True(await sockets.DrillAsync(9706, default) is { Avatar: true });
        Assert.Null(creatures.SealTool(2683240)); // The client knows it, the archive does not.
        Assert.Equal(CreatureSealTool.Ordinary, creatures.SealTool(2683241));
        Assert.Equal(CreatureSealTool.Sacred, creatures.SealTool(2683804));
        Assert.Null(creatures.SealTool(9703));
        Assert.True((await use.GetAsync(25, default))!.PetRenameCard);
        Assert.False((await use.GetAsync(9704, default))!.PetRenameCard);
    }

    [Fact]
    public async Task The_A21_card_window_and_the_two_card_settlement_policy_are_separate()
    {
        using var file = new Fixture();
        file.Add(2600479, "[expert town potion]").Tag("[monstercard bind]").Int(0).End();
        file.Add(10006169, "[expert town potion]").Tag("[monstercard bind]").Int(2).Tag("[server card compound]").End();
        file.Add(9704, "[expert town potion]").Tag("[monstercard bind]").Int(2).Tag("[server card compound]").End();
        var cards = new PvfEquipmentEnchantContentSource(file.Open());
        Assert.Null(await cards.GetBinderTypeAsync(2600479, default));
        Assert.Equal(2, await cards.GetBinderTypeAsync(10006169, default));
        Assert.Null(await cards.GetBinderTypeAsync(9704, default));
    }

    [Fact]
    public async Task Quality_reader_skips_empty_templates_and_never_treats_broken_restrictions_as_unrestricted()
    {
        using var file = new Fixture();
        file.AddEmpty(9500);
        file.Add(9501, "[gold kaleido]").Tag("[usable equip type]").Tag("[/usable equip type]").End();
        file.Add(9502, "[gold kaleido]").Tag("[usable equip type]").Int(1).End();
        file.Add(9503, "[gold kaleido]").Tag("[action type]").Quoted("[upgrade cargo]").End();
        file.Add(9504, "[gold kaleido]", 1).End();
        file.Add(9505, "[gold kaleido]").Tag("[stackable type]").Quoted("[gold kaleido]").Int(0).End();
        file.Add(9506, "[gold kaleido]").Tag("[action type]").Quoted("[kaleido]").Int(0)
            .Tag("[usable equip type]").Quoted("[weapon]").Tag("[/usable equip type]").End();
        var quality = new PvfEquipmentQualityDefinitionSource(file.Open());
        foreach (var id in Enumerable.Range(9500, 6)) Assert.Null(await quality.FindAsync(id, default));
        var valid = await quality.FindAsync(9506, default);
        Assert.True(valid is { Highest: true, AllowedEquipmentTypes: not null });
        Assert.Equal("weapon", Assert.Single(valid.AllowedEquipmentTypes));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("[server no defaults]")]
    [InlineData("[server lock avatar rewards]")]
    public async Task A_changed_stock_box_needs_an_explicit_decision_before_its_rewards_become_tradable(string? policy)
    {
        using var file = new Fixture();
        var box = file.Add(9001, "[booster]", path: "cash/chn_20141111_SAO_Package/weaponavatarbox1_10007316.stk")
            .Tag("[booster info]").Tag("[avatar]").Int(1).Int(101600023).Int(100000).Int(1).Int(3).Int(0)
            .Tag("[/avatar]").Tag("[/booster info]");
        if (policy is not null) box.Tag(policy);
        box.End();
        var shop = new PvfCeraShopDefinitionSource(file.Open());
        var packages = new PvfPackageOpeningDefinitionSource(file.Provider, shop, new PvfItemPlacementDefinitionSource(file.Provider));
        var opening = await packages.GetAsync(9001, default);
        Assert.NotNull(opening);
        var product = await shop.GetItemAsync(9001, default);
        Assert.NotNull(product);
        if (policy is null)
        {
            Assert.Contains("Invalid package extension", opening.Diagnostics);
            Assert.Contains(product.Diagnostics, d => d.Code == "InvalidServerDeclaration");
            return;
        }
        Assert.Empty(opening.Diagnostics);
        Assert.Empty(product.Diagnostics);
        var reward = Assert.Single(Assert.Single(opening.Pools).Choices).Reward;
        Assert.Equal(policy == "[server lock avatar rewards]" ? 1 : 0, reward.TradeRestriction);
    }

    [Fact]
    public async Task Purchase_delivery_does_not_trigger_or_hide_a_real_purchase_restriction()
    {
        using var file = new Fixture();
        foreach (var id in new[] { 9001, 9002, 9003, 9004, 9005 })
        {
            var box = file.Add(id, "[booster]", id == 9005 ? 2 : 0)
                .Tag("[booster info]").Tag("[etc]").Int(1).Int(9101).Int(1000).Int(4).Tag("[/etc]")
                .Tag("[etc]").Int(1).Int(9102).Int(1000).Int(4).Tag("[/etc]").Tag("[/booster info]");
            if (id == 9002) box.Tag("[unknown purchase restriction]").Int(1);
            box.Tag("[server no defaults]").Tag("[server purchase reward pair]").Int(9101).Int(id == 9003 ? 9103 : 9102);
            if (id == 9004) box.Tag("[server purchase reward pair]").Int(9101).Int(9102);
            box.End();
        }
        var shop = new PvfCeraShopDefinitionSource(file.Open());
        var packages = new PvfPackageOpeningDefinitionSource(file.Provider, shop, new PvfItemPlacementDefinitionSource(file.Provider));
        var valid = await shop.GetItemAsync(9001, default);
        Assert.NotNull(valid);
        Assert.Empty(valid.Diagnostics);
        Assert.Equal(new[] { new CeraShopComponent(9101, 4, 0), new CeraShopComponent(9102, 4, 0) }, valid.Components);
        Assert.Empty((await packages.GetAsync(9001, default))!.Diagnostics);
        var blocked = await shop.GetItemAsync(9002, default);
        Assert.Contains(blocked!.Diagnostics, row => row.Code == "PurchaseRestriction" && row.Detail == "[unknown purchase restriction]");
        foreach (var id in new[] { 9003, 9004, 9005 })
        {
            Assert.Contains((await shop.GetItemAsync(id, default))!.Diagnostics, row => row.Code == "MalformedHammerBundle");
            Assert.Contains("Invalid package extension", (await packages.GetAsync(id, default))!.Diagnostics);
        }
    }

    [Fact]
    public async Task Timed_potions_use_the_effect_table_and_a_separate_explicit_event_association()
    {
        using var file = new Fixture();
        var mapping = file.Builder.AddScript("etc", "variousbuffstackablelist.etc");
        file.Builder.AddScript("etc", "variousbufflist.etc").Tag("[index]").Int(119)
            .Tag("[system group]").Quoted("random_box_buff")
            .Tag("[type]").Quoted("expire_time").Tag("[param]").Int(0).Int(0).Tag("[/param]")
            .Tag("[name]").Quoted("village_move_speed").Tag("[param]").Int(17).Tag("[/index]").End();
        foreach (var id in Enumerable.Range(801, 11))
        {
            var item = file.Add(id, "[expert town potion]").Tag("[stat change duration]").Int(234000)
                .Quoted(id == 809 ? "party" : "myself")
                .Tag("[effect maintenance]").Int(1).Int(1).Int(1).Int(1);
            if (id is not (802 or 806)) item.Tag("[usable event]").Int(id == 803 ? 2284 : 671);
            if (id == 804) item.Tag("[usable event]").Int(671);
            if (id == 810) item.Tag("[action type]").Quoted("[upgrade cargo]");
            if (id == 811) item.Tag("[increase status type]").Quoted("exp");
            if (id != 803) item.Tag("[server timed potion]").Int(id is 802 or 805 ? 0 : 671);
            item.End();
            if (id != 807)
                mapping.Tag("[index]").Int(id).Tag("[probability buff list]").Int(119).Int(id == 808 ? 99 : 100)
                    .Tag("[/probability buff list]").Tag("[/index]");
        }
        mapping.End();
        var source = new PvfItemUseRuleDefinitionSource(file.Open());
        foreach (var id in new[] { 801, 802 })
        {
            var valid = await source.GetAsync(id, default);
            Assert.True(valid is { IsReadable: true, EffectDurationMilliseconds: 234000, PotionBuff.Kind: PotionBuffKind.TownSpeed });
            Assert.Equal(17, Assert.Single(valid.PotionBuff.Options).Amount);
        }
        Assert.Null((await source.GetAsync(803, default))!.PotionBuff);
        foreach (var id in Enumerable.Range(804, 8))
            Assert.False((await source.GetAsync(id, default))!.IsReadable);
    }

    [Fact]
    public void A_duplicate_effect_or_ambiguous_probability_choice_never_turns_into_a_timed_potion()
    {
        using var file = new Fixture();
        file.Add(1, "[etc]").End();
        var definitions = file.Builder.AddScript("etc", "variousbufflist.etc");
        foreach (var id in new[] { 51, 52, 52, 53, 54 })
        {
            definitions.Tag("[index]").Int(id).Tag("[system group]").Quoted("random_box_buff")
                .Tag("[name]").Quoted("epic_rarity_item_drop_rate").Tag("[param]").Int(10);
            if (id != 54)
                definitions.Tag("[type]").Quoted(id == 53 ? "dungeon_one_match" : "expire_time")
                    .Tag("[param]").Int(0).Int(0).Tag("[/param]");
            definitions.Tag("[/index]");
        }
        definitions.End();
        var table = file.Builder.AddScript("etc", "variousbuffstackablelist.etc");
        foreach (var id in new[] { 51, 52, 53, 54 })
            table.Tag("[index]").Int(id + 700).Tag("[probability buff list]").Int(id).Int(100)
                .Tag("[/probability buff list]").Tag("[/index]");
        table.Tag("[index]").Int(755).Tag("[probability buff list]").Int(51).Int(40).Int(51).Int(60)
            .Tag("[/probability buff list]").Tag("[/index]").End();
        var catalog = PvfPotionBuffs.Load(file.Open().Archive);
        Assert.Equal(751, Assert.Single(catalog.Timed).Key);
        var fallback = new PvfSection("[probability buff list]", [new(PvfTokenKind.Int32, 52), new(PvfTokenKind.Int32, 100)]);
        Assert.Null(catalog.TimedFor(756, fallback));
    }

    [Fact]
    public void Missing_legacy_buff_can_be_supplied_but_malformed_and_duplicate_native_rows_remain_invalid()
    {
        using var file = new Fixture();
        file.Add(1, "[etc]").End();
        file.Builder.AddScript("etc", "variousbufflist.etc")
            .Tag("[index]").Int(888).Tag("[system group]").Quoted("random_box_buff")
            .Tag("[type]").Quoted("expire_time").Tag("[param]").Int(0).Int(0).Tag("[/param]")
            .Tag("[name]").Quoted("epic_rarity_item_drop_rate").Tag("[param]").Int(73).Tag("[/index]").End();
        var table = file.Builder.AddScript("etc", "variousbuffstackablelist.etc");
        foreach (var (id, weight) in new[] { (702, 90), (703, 100), (703, 100), (704, 100) })
            table.Tag("[index]").Int(id).Tag("[probability buff list]").Int(888).Int(weight)
                .Tag("[/probability buff list]").Tag("[/index]");
        table.End();
        var catalog = PvfPotionBuffs.Load(file.Open().Archive);
        var fallback = new PvfSection("[probability buff list]", [new(PvfTokenKind.Int32, 888), new(PvfTokenKind.Int32, 100)]);
        Assert.Null(catalog.TimedFor(701, null));
        Assert.Equal(73, Assert.Single(catalog.TimedFor(701, fallback)!.Options).Amount);
        Assert.Null(catalog.TimedFor(702, fallback));
        Assert.Null(catalog.TimedFor(703, fallback));
        Assert.Equal(888, Assert.Single(catalog.TimedFor(704, null)!.Options).BuffId);
        var repurposed = catalog with { Buffs = new Dictionary<int, (PotionBuffKind, int)> { [888] = (PotionBuffKind.TownSpeed, 73) } };
        Assert.Null(repurposed.TimedFor(701, fallback));
    }

    [Fact]
    public void Guess_digits_are_not_an_id_range_and_random_drop_requires_one_box()
    {
        using var file = new Fixture();
        for (int digit = -1; digit <= 9; digit++)
            file.Add(2401 + 17 * digit, "[expert town potion]").Tag("[action type]").Quoted("[guess number item]").Int(digit).Int(1).End();
        file.Add(9127, "[expert town potion]").Tag("[action type]").Quoted("[guess number item]").Int(7).Int(1).End();
        file.Add(9128, "[expert town potion]").Tag("[action type]").Quoted("[guess number item]").Int(4).Int(2).End();
        var items = new PvfGuessNumberItemContentSource(new(file.Open())).Load();
        Assert.NotNull(items);
        Assert.Equal(2384, items.Box);
        Assert.Equal(7, items.DigitsByItem[9127]);
        Assert.Equal(1, items.DigitsByItem[2418]);
        Assert.False(items.DigitsByItem.ContainsKey(9128));
        using var ambiguous = new Fixture();
        for (int digit = -1; digit <= 9; digit++)
            ambiguous.Add(4000 + digit, "[expert town potion]").Tag("[action type]").Quoted("[guess number item]").Int(digit).Int(1).End();
        ambiguous.Add(5000, "[expert town potion]").Tag("[action type]").Quoted("[guess number item]").Int(-1).Int(1).End();
        Assert.Null(new PvfGuessNumberItemContentSource(new(ambiguous.Open())).Load());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Decoration_follows_each_stage_and_rejects_duplicate_rows(bool duplicate)
    {
        using var file = new Fixture();
        file.Add(9921, "[etc]").Tag("[action type]").Quoted("[seria room deco]").End();
        file.Add(9923, "[etc]").Tag("[action type]").Quoted("[seria room deco]").End();
        file.Builder.AddScript("event", "seriaroomdecoanimation.evt").Tag("[using item]")
            .Int(2).Int(9921).Int(duplicate ? 2 : 1).Int(9923).Tag("[/using item]").End();
        var source = new PvfSeriaDecorationMaterialSource(file.Open(), new(file.Provider));
        if (duplicate) Assert.Null(source.Load());
        else Assert.Equal([9923, 9921], source.Load());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Wedding_ring_ticket_must_agree_with_the_level_in_both_tables(bool wrongAction)
    {
        using var file = new Fixture();
        var wedding = file.Builder.AddScript("etc", "weddingsystem.etc").Tag("[upgrade ring ticket]").Int(0).Int(0);
        for (var n = 1; n <= 5; n++)
        {
            var item = 6123 + n * 29;
            wedding.Int(item).Int(1);
            file.Add(item, "[etc]", 1).Tag("[action type]").Quoted("[upgrade wedding ring]").Int(wrongAction && n == 3 ? 4 : n).End();
        }
        wedding.Tag("[/upgrade ring ticket]").End();
        var archive = file.Open().Archive;
        var result = PvfMarriageHousingContentSource.RingTickets(archive,
            PvfListFile.Paths(archive, "stackable/stackable.lst", prefix: "stackable/"),
            PvfDocument.Open(archive, "etc/weddingsystem.etc"));
        if (wrongAction) Assert.Empty(result);
        else Assert.Equal(6210, result[3]);
    }

    private sealed class Fixture : IDisposable
    {
        internal readonly PvfArchiveBuilder Builder = new();
        private readonly PvfArchiveBuilder.ScriptWriter index;
        private readonly string filename = Path.Combine(Path.GetTempPath(), $"bindings-{Guid.NewGuid():N}.pvf");
        internal PvfContentOptions Options { get; }
        internal PvfArchiveProvider Provider { get; private set; } = null!;

        internal Fixture()
        {
            Options = new() { ArchivePath = filename };
            index = Builder.AddScript("stackable", "stackable.lst");
            Builder.AddScript("equipment", "equipment.lst").Int(23).Quoted("unused.equ").End();
            Builder.AddScript("creature", "creature.lst").Int(27).Quoted("unused.cre").End();
            Builder.AddScript("etc", "premiumlist_new.etc").Tag("[type]").Int(1).End();
            Builder.AddScript("etc", "accountcargo.etc").Tag("[required level]").Int(60).End();
            Builder.AddScript("etc", "cerashop.etc").Tag("[item]").Int(9001).Int(9301).Int(1).Int(0).Int(0)
                .Int(100).Quoted("one").Int(0).Int(0).End();
        }

        internal PvfArchiveBuilder.ScriptWriter Add(int id, string type, int subtype = 0, string? path = null)
        {
            path ??= $"custom-{id}.stk";
            index.Int(id).Quoted(path);
            var full = "stackable/" + path;
            var slash = full.LastIndexOf('/');
            return Builder.AddScript(full[..slash], full[(slash + 1)..]).Tag("[stackable type]").Quoted(type).Int(subtype);
        }

        internal void AddEmpty(int id)
        {
            index.Int(id).Quoted($"empty-{id}.stk");
            Builder.AddScript("stackable", $"empty-{id}.stk").End();
        }

        internal PvfArchiveProvider Open()
        {
            index.End();
            File.WriteAllBytes(filename, Builder.Build());
            return Provider = new(Options);
        }

        public void Dispose()
        {
            Provider?.Dispose();
            File.Delete(filename);
        }
    }
}
