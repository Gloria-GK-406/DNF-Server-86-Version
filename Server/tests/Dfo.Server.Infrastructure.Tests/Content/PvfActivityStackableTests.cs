using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Application.Events;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Testing;

namespace Dfo.Server.Infrastructure.Tests.Content;

[Trait("Category", "Unit")]
public sealed partial class PvfActivityStackableTests
{
    [Fact]
    public async Task Moved_potion_drives_the_calendar_feed_cost_and_native_recipe_without_claiming_other_recipes()
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst")
            .Int(721).Quoted("leaf.stk").Int(988).Quoted("potion.stk")
            .Int(490001020).Quoted("other.stk").Int(490001021).Quoted("other-product.stk").End();
        Material(builder, "leaf.stk", 988);
        Product(builder, "potion.stk", 721, 9, 988).Tag("[server beanstalk potion]").Int(1).End();
        Material(builder, "other.stk", 490001021);
        Product(builder, "other-product.stk", 490001020, 4, 490001021).End();
        using var file = new BuiltArchive(builder);
        var source = new PvfBeanstalkItemContentSource(new(file.Provider));
        var rules = new BeanstalkRuleService(TestRequired.Absent<IDungeonDefinitionSource>(), new(4, 1, 2), source);
        Assert.Equal(988, rules.CalendarFacts()!.PotionItemId);
        Assert.Equal(BeanstalkItemAction.CraftPotion, rules.ItemAction(721));
        Assert.Equal(BeanstalkItemAction.Cultivate, rules.ItemAction(988));
        Assert.Equal(BeanstalkItemAction.Unsupported, rules.ItemAction(490001020));
        Assert.Equal(BeanstalkItemAction.Unsupported, rules.ItemAction(490001021));
        var slot = new BusinessSlot(BusinessInventorySpace.Consumable, 4);
        Assert.Equal(new BeanstalkCultivation(3, new(slot, 988, 1)), rules.Cultivation(2, slot));
        Assert.Null(rules.Cultivation(3, slot));
        var recipes = new PvfRecipeContentSource(file.Provider);
        // A minimal archive need not define NPC production menus for ordinary compounds.
        Assert.Equal(4, await recipes.WarmAsync(default));
        Assert.Equal(new RecipeAmount(721, 9), Assert.Single((await recipes.GetAsync(721, default))!.Required));
        Assert.NotNull(await recipes.GetAsync(490001020, default));
        Assert.True((await new PvfItemUseRuleDefinitionSource(file.Provider).GetAsync(988, default))!.IsReadable);
    }

    [Theory]
    [InlineData("red-envelope")]
    [InlineData("filename-only")]
    [InlineData("disabled")]
    [InlineData("duplicate")]
    [InlineData("conflict")]
    [InlineData("nested")]
    [InlineData("mistyped")]
    [InlineData("wrong-target")]
    [InlineData("wrong-material")]
    [InlineData("zero-cost")]
    [InlineData("ambiguous")]
    [InlineData("equipment")]
    public void Stock_path_never_overrides_a_broken_or_disabled_cultivation_declaration(string defect)
    {
        var builder = new PvfArchiveBuilder();
        var path = defect == "nested" ? "renamed.stk" : "chn_490001021.stk";
        builder.AddScript("stackable", "stackable.lst")
            .Int(721).Quoted("leaf.stk").Int(988).Quoted(path).Int(990).Quoted("second.stk")
            .Int(983).Quoted("second-leaf.stk").End();
        Material(builder, "leaf.stk", defect == "wrong-material" ? 1000 : 988);
        var product = Product(builder, path, 721, defect == "zero-cost" ? 0 : 4,
            defect switch { "wrong-target" => 986, "red-envelope" => 0, _ => 988 });
        if (defect is "red-envelope" or "wrong-target" or "wrong-material" or "zero-cost" or "ambiguous" or "equipment")
            product.Tag("[server beanstalk potion]").Int(1);
        switch (defect)
        {
            case "disabled": product.Tag("[server beanstalk potion]").Int(0); break;
            case "duplicate": product.Tag("[server beanstalk potion]").Int(1).Tag("[server beanstalk potion]").Int(1); break;
            case "conflict": product.Tag("[server beanstalk potion]").Int(1).Tag("[server skill points]").Int(2).Int(0); break;
            case "nested": product.Tag("[nested]").Tag("[server beanstalk potion]").Int(1).Tag("[/nested]"); break;
            case "mistyped": product.Tag("[server beanstalk potion]").Quoted("1"); break;
            case "ambiguous":
                Material(builder, "second-leaf.stk", 990);
                Product(builder, "second.stk", 983, 4, 990).Tag("[server beanstalk potion]").Int(1).End();
                break;
            case "equipment": builder.AddScript("equipment", "equipment.lst").Int(988).Quoted("item.equ").End(); break;
        }
        product.End();
        using var file = new BuiltArchive(builder);
        Assert.Null(new PvfBeanstalkItemContentSource(new(file.Provider)).Load());
    }

    [Theory]
    [InlineData("neither")]
    [InlineData("no-shops")]
    [InlineData("no-npcs")]
    [InlineData("empty-menus")]
    public async Task Optional_production_menus_do_not_prevent_warming_or_crafting_an_activity_recipe(string menus)
    {
        var builder = JewelryBuilder();
        if (menus is "no-shops" or "empty-menus") builder.AddScript("npc", "npc.lst").End();
        if (menus is "no-npcs" or "empty-menus") builder.AddScript("itemshop", "itemshop.lst").End();
        using var file = new BuiltArchive(builder);
        var recipes = new PvfRecipeContentSource(file.Provider);
        Assert.Equal(2, await recipes.WarmAsync(default));
        Assert.Equal(new RecipeAmount(211, 7), Assert.Single((await recipes.GetAsync(211, default))!.Required));
    }

    [Fact]
    public async Task Jewelry_uses_the_native_entrance_pair_recipe_limit_and_thresholds()
    {
        using var file = new BuiltArchive(JewelryBuilder());
        var source = new PvfJewelryBattleContentSource(file.Provider, new(file.Provider));
        var rules = new JewelryBattleRuleService(new(true, true, 15), TestRequired.Absent<IItemPlacementRuleService>(),
            TestRequired.Absent<IMaterialConsumptionRuleService>(), TestRequired.Absent<IDungeonDefinitionSource>(),
            TestRequired.Absent<ITownDefinitionSource>(), source);
        Assert.Equal(181, rules.TicketItemId);
        Assert.Equal(2, source.Load()!.TicketCount);
        Assert.True(rules.IsFragment(211));
        Assert.False(rules.IsFragment(490003589));
        var plan = await new PvfRecipeContentSource(file.Provider).GetAsync(211, default);
        Assert.Equal(new RecipeAmount(211, 7), Assert.Single(plan!.Required));
        Assert.Equal(new RecipeAmount(181, 1), Assert.Single(plan.Produced));
        var day = new DateOnly(2035, 1, 1);
        Assert.Equal(JewelryBattleStartStatus.DailyLimit,
            rules.CheckAdmission(new(day, 3), day, DateTimeOffset.UnixEpoch, false));
        var (_, awards, coins) = rules.Settle(new(Completed: 1), 31);
        Assert.Equal(12, coins);
        Assert.Equal([new ItemDeliveryGrant(478, 12), new ItemDeliveryGrant(422, 1)], awards);
        Assert.Empty(rules.Settle(new(), 0).Awards);
        Assert.Equal(3, rules.Settle(new(), 22).Coins);
    }

    [Theory]
    [InlineData(3037, 11, false)]
    [InlineData(6515, 3, false)]
    [InlineData(181, 3, true)]
    public async Task Jewelry_only_reserves_and_accepts_a_ticket_deliverable_in_an_ordinary_bag(int ticket, byte kind, bool usable)
    {
        using var file = new BuiltArchive(JewelryBuilder(ticket: ticket));
        var source = new PvfJewelryBattleContentSource(file.Provider, new(file.Provider));
        var placements = TestRequired.Absent<IItemPlacementDefinitionSource>((method, _) =>
            method.Name == nameof(IItemPlacementDefinitionSource.GetAsync)
                ? ValueTask.FromResult<ItemPlacement?>(new(kind, 99, new(BusinessInventorySpace.Material, 0, 55))) : null);
        var rules = new JewelryBattleRuleService(new(true, false, 0),
            new ItemPlacementRuleService(placements, TestRequired.Absent<IEquipmentSlotDefinitionSource>()),
            new MaterialConsumptionRuleService(), TestRequired.Absent<IDungeonDefinitionSource>(),
            TestRequired.Absent<ITownDefinitionSource>(), source);
        Assert.Equal(usable, (await rules.CheckAvailabilityAsync(default)).UnavailableReason is null);
        Assert.Equal(usable ? ticket : 0, await rules.TicketItemIdAsync(default));
    }

    [Fact]
    public void Jewelry_skips_locked_expired_and_non_bag_sources_when_combining_the_ticket_price()
    {
        using var file = new BuiltArchive(JewelryBuilder());
        var rules = new JewelryBattleRuleService(new(true, false, 0), TestRequired.Absent<IItemPlacementRuleService>(),
            new MaterialConsumptionRuleService(), TestRequired.Absent<IDungeonDefinitionSource>(),
            TestRequired.Absent<ITownDefinitionSource>(), new PvfJewelryBattleContentSource(file.Provider, new(file.Provider)));
        var now = DateTimeOffset.FromUnixTimeSeconds(1000);
        var ticket = new ItemSnapshot { ItemId = 181, IsPile = true, Count = 1, LegacyKind = 3 };
        var first = new BusinessSlot(BusinessInventorySpace.Material, 4);
        var second = new BusinessSlot(BusinessInventorySpace.Material, 7);
        ItemReference[] shortfall =
        [
            Held(new(BusinessInventorySpace.Material, 0), ticket with { ExpireTime = 1000 }),
            Held(new(BusinessInventorySpace.Material, 1), ticket with { EquipmentLockId = 1 }),
            Held(new(BusinessInventorySpace.Material, 2), ticket with { ItemId = 182 }),
            Held(new(BusinessInventorySpace.Material, 3), ticket with { IsPile = false }),
            Held(new(BusinessInventorySpace.TowerQuickSlot, 0), ticket),
            Held(new(BusinessInventorySpace.SharedMaterial, 0), ticket),
            Held(first, ticket with { ExpireTime = 1001 }),
        ];
        Assert.Null(rules.AdmissionCosts(shortfall, now));
        Assert.Equal([new MaterialCost(first, 181, 1), new MaterialCost(second, 181, 1)],
            rules.AdmissionCosts([.. shortfall, Held(second, ticket with { Count = 5 })], now));

        static ItemReference Held(BusinessSlot slot, ItemSnapshot item) => new(new object(), default, slot.Index, 1, item, slot);
    }

    [Theory]
    [InlineData("bad-link")]
    [InlineData("bad-quantity")]
    [InlineData("duplicate-entry")]
    [InlineData("bad-score")]
    [InlineData("bad-limit")]
    [InlineData("bad-milestone")]
    public void Jewelry_does_not_guess_the_fragment_or_use_stock_ids_on_invalid_content(string defect)
    {
        using var file = new BuiltArchive(JewelryBuilder(defect));
        var result = new PvfJewelryBattleContentSource(file.Provider, new(file.Provider)).Load();
        if (defect == "bad-link") Assert.Null(Assert.IsType<JewelryBattleContent>(result).FragmentId);
        else Assert.Null(result);
    }

    [Fact]
    public async Task Ticket_phase_and_native_action_are_both_required_and_the_first_phase_owns_the_daily_counter()
    {
        using var file = new BuiltArchive(SnorkelingBuilder());
        var source = new PvfSnorkelingContentSource(file.Provider, new(file.Provider));
        var rules = new SnorkelingRuleService(TestRequired.Absent<INpcShopDefinitionSource>(),
            TestRequired.Absent<IDungeonDefinitionSource>(), TestRequired.Absent<ITownDefinitionSource>(), source);
        var state = new SnorkelingProgress(1, 0, 0, false, 0, 0);
        Assert.Equal(new SnorkelingPhase(318, 624), source.Load()!.Phases[2]);
        var coral = rules.DrawReward(0, 1, 200)!.Value;
        Assert.Equal(SnorkelingCatch.Coral, coral.Catch);
        Assert.Equal(new ItemDeliveryGrant(588, 7), Assert.Single(coral.Grants));
        var before = rules.DrawReward(4, 1, 99)!.Value;
        var after = rules.DrawReward(4, 1, 100)!.Value;
        Assert.Equal(SnorkelingCatch.FirstFish, before.Catch);
        Assert.Equal(new ItemDeliveryGrant(861, 5), Assert.Single(before.Grants));
        Assert.Equal(SnorkelingCatch.FourthFish, after.Catch);
        Assert.Equal(new ItemDeliveryGrant(864, 8), Assert.Single(after.Grants));
        Assert.True(rules.UseTicket(2, false, 318, state).Next.TicketUsed);
        Assert.Equal(1, rules.UseTicket(2, true, 472, state).Next.EquipmentLevel);
        foreach (var id in new[] { 919, 472, 490002341, 490002425 })
            Assert.Throws<OpeningRejectedException>(() => rules.UseTicket(2, false, id, state));
        Assert.Throws<OpeningRejectedException>(() => rules.UseTicket(2, true, 318, state));
        Assert.Throws<OpeningRejectedException>(() => rules.UseTicket(2, false, 318, state with { TicketUsed = true }));
        Assert.Throws<OpeningRejectedException>(() => rules.UseTicket(2, true, 472, state with { EquipmentLevel = 4 }));
        var key = new NpcShopPurchaseKey("account", 1, SnorkelingContent.NpcId, 919, "day");
        Assert.Equal(rules.ScopePurchaseCounter(key, "season", 1), rules.ScopePurchaseCounter(key with { ItemId = 318 }, "season", 2));
        Assert.Equal(919, rules.ScopePurchaseCounter(key with { ItemId = 318 }, "season", 2).ItemId);
        Assert.Equal("season:2:day", rules.ScopePurchaseCounter(key with { ItemId = 490002340 }, "season", 2).Period);
        var use = await new PvfItemUseRuleDefinitionSource(file.Provider).GetAsync(318, default);
        Assert.True(use!.IsReadable);
        Assert.Empty(use.ConsumeItems);
    }

    [Theory]
    [InlineData("ambiguous")]
    [InlineData("malformed")]
    [InlineData("duplicate")]
    [InlineData("wrong-action")]
    [InlineData("extra-operand")]
    [InlineData("unmarked")]
    [InlineData("bad-upgrade")]
    [InlineData("duplicate-upgrade")]
    [InlineData("missing-offer")]
    [InlineData("alias-offer")]
    [InlineData("self-offer")]
    [InlineData("offer-as-ticket")]
    [InlineData("phase-only")]
    [InlineData("missing-event")]
    [InlineData("duplicate-mask")]
    [InlineData("missing-mask")]
    [InlineData("bad-level")]
    [InlineData("missing-fish")]
    [InlineData("missing-coral")]
    [InlineData("mixed-coral")]
    [InlineData("bad-weight")]
    [InlineData("bad-total")]
    [InlineData("bad-count")]
    [InlineData("duplicate-rewards")]
    public void An_invalid_chance_or_upgrade_declaration_cannot_enable_the_second_phase(string defect)
    {
        using var file = new BuiltArchive(SnorkelingBuilder(defect));
        var result = new PvfSnorkelingContentSource(file.Provider, new(file.Provider)).Load();
        Assert.False(result?.Phases.ContainsKey(2) ?? false);
    }

    [Theory]
    [InlineData("no-contents")]
    [InlineData("wrong-coral")]
    [InlineData("extra-coral")]
    [InlineData("duplicate-coral")]
    [InlineData("bad-pool")]
    [InlineData("lottery-coral")]
    [InlineData("wrong-draws")]
    [InlineData("bad-pool-header")]
    [InlineData("missing-prize")]
    [InlineData("untyped-prize")]
    [InlineData("bad-prize-quantity")]
    [InlineData("ticket-on-normal-fish")]
    [InlineData("missing-ticket")]
    [InlineData("other-ticket")]
    [InlineData("mixed-tickets")]
    [InlineData("duplicate-ticket")]
    [InlineData("unmarked-extra-ticket")]
    [InlineData("wrong-offer-currency")]
    [InlineData("ambiguous-offer-currency")]
    public void Snorkeling_rejects_unusable_or_mixed_phase_prizes_even_in_the_regular_mask_group(string defect)
    {
        using var file = new BuiltArchive(SnorkelingBuilder(defect));
        Assert.Null(new PvfSnorkelingContentSource(file.Provider, new(file.Provider)).Load());
    }

    [Theory]
    [InlineData("[cera package]", 587)]
    [InlineData("[cera booster]", 919)]
    [InlineData("[CERA PACKAGE]", 587)]
    public void A_fish_bonus_must_not_auto_unpack_a_second_phase(string type, int hidden)
    {
        // 599 is an extra reward beside the valid coral and chance ticket.
        using var file = new BuiltArchive(SnorkelingBuilder(nested: type, hidden: hidden));
        var index = new PvfActivityStackableIndex(file.Provider);
        var bonus = PvfPackageOpeningDefinitionSource.Parse(599, index.OpenStackable(599)!.Sections,
            token => file.Provider.Archive.ResolveString(token.Value));
        Assert.True(bonus.ExpandsWhenGranted);
        Assert.Empty(bonus.Diagnostics);
        Assert.Equal(hidden, Assert.Single(bonus.FixedRewards).ItemId);
        Assert.Null(new PvfSnorkelingContentSource(file.Provider, index).Load());
    }

    [Fact]
    public async Task Anvil_arrival_uses_the_declared_npc_and_town_instead_of_the_potion_number()
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(874).Quoted("moved.stk").Int(490000661).Quoted("other.stk").End();
        builder.AddScript("stackable", "moved.stk").Tag("[stackable type]").Quoted("[npc teleport potion]")
            .Int(367).Int(0).Int(0).Int(0).Tag("[int data]").Int(2).End();
        builder.AddScript("stackable", "other.stk").Tag("[stackable type]").Quoted("[npc teleport potion]")
            .Int(901).Int(0).Int(0).Int(0).Tag("[int data]").Int(2).End();
        using var file = new BuiltArchive(builder);
        var source = new PvfTeleportConsumableDefinitionSource(file.Provider);
        var moved = (await source.GetAsync(874, default))!;
        Assert.Equal([2], moved.TownIds);
        Assert.NotNull(PhantomAnvilRuleService.TeleportDestination(moved.NpcId!.Value, 2));
        Assert.Null(PhantomAnvilRuleService.TeleportDestination(moved.NpcId.Value, 1));
        var unrelated = (await source.GetAsync(490000661, default))!;
        Assert.Null(PhantomAnvilRuleService.TeleportDestination(unrelated.NpcId!.Value, 2));
    }

    private static PvfArchiveBuilder JewelryBuilder(string? defect = null, int ticket = 181)
    {
        var b = new PvfArchiveBuilder();
        b.AddScript("stackable", "stackable.lst").Int(ticket).Quoted("pass.stk").Int(211).Quoted("piece.stk").End();
        Material(b, "piece.stk", defect == "bad-link" ? 72 : ticket);
        Product(b, "pass.stk", 211, 7, null).End();
        var entry = b.AddScript("event/chn_event", "chn_jewelrybattle.evt")
            .Tag("[entrance item]").Int(ticket).Int(defect == "bad-quantity" ? 0 : 2)
            .Tag("[max enterance count]").Int(defect == "bad-limit" ? 0 : 3)
            .Tag("[play score Reward List]").Int(1).Int(478).Int(3).Int(defect == "bad-score" ? 1 : 31).Int(478).Int(12)
            .Tag("[/play score Reward List]").Tag("[accumulate Join Reward List]").Int(1).Int(2).Int(422);
        if (defect == "bad-milestone") entry.Int(2).Int(2).Int(423);
        entry.Tag("[/accumulate Join Reward List]");
        if (defect == "duplicate-entry") entry.Tag("[entrance item]").Int(182).Int(1);
        entry.End();
        return b;
    }

    private static PvfArchiveBuilder SnorkelingBuilder(string? defect = null, string? nested = null, int hidden = 0)
    {
        var b = new PvfArchiveBuilder();
        var list = b.AddScript("stackable", "stackable.lst").Int(919).Quoted("first.stk").Int(318).Quoted("second.stk")
            .Int(472).Quoted("upgrade.stk").Int(721).Quoted("another.stk");
        foreach (var id in new[] { 587, 588, 599, 622, 624, 625 })
        {
            list.Int(id).Quoted($"{id}.stk");
            if (id == 588 && defect == "missing-coral") continue;
            if (id == 599 && nested is not null)
            {
                b.AddScript("stackable", $"{id}.stk").Tag("[stackable type]").Quoted(nested).Int(0)
                    .Tag("[package data]").Int(hidden).Int(1).Tag("[/package data]").End();
                continue;
            }
            if (id == 599 && defect == "untyped-prize")
            {
                b.AddScript("stackable", $"{id}.stk").Tag("[name]").Quoted("Untyped prize").End();
                continue;
            }
            var item = b.AddScript("stackable", $"{id}.stk").Tag("[stackable type]").Quoted(id < 600 ? "[material]" : "[booster]").Int(0);
            if (id >= 600)
            {
                var current = id == 624 && defect != "wrong-offer-currency" || id == 622 && defect == "ambiguous-offer-currency";
                item.Tag("[need material]").Int(current ? 588 : 587).Int(40).Tag("[/need material]");
            }
            item.End();
        }
        foreach (var id in new[] { 851, 852, 853, 854, 861, 862, 863, 864 })
        {
            list.Int(id).Quoted($"{id}.stk");
            if (id == 864 && defect == "missing-fish") continue;
            var box = b.AddScript("stackable", $"{id}.stk").Tag("[stackable type]").Quoted("[booster]").Int(0);
            if (id == 852 && defect == "no-contents") { box.End(); continue; }
            box.Tag("[booster info]");
            if (id == 852 && defect == "bad-pool-header") box.Int(123);
            // Put an unrelated prize first so the phase checks cannot depend on pool order.
            Prize(id == 862 && defect == "missing-prize" ? 999 : 599, id == 861 && defect == "bad-prize-quantity" ? 0 : 5);
            Prize(id == 851 && defect == "wrong-coral" ? 587 : 588, id < 860 ? 2 : 7,
                id == 853 && defect == "bad-pool" ? 0 : 10000);
            if (id == 863 && defect == "extra-coral") Prize(587, 1);
            if (id == 861 && defect == "duplicate-coral") Prize(588, 1);
            if (id == 851 && defect == "ticket-on-normal-fish") Prize(318, 1);
            if (id == 854 && defect != "missing-ticket") Prize(defect == "other-ticket" ? 919 : 318, 1);
            if (id == 864) Prize(318, 1);
            if (id == 864 && defect == "mixed-tickets") Prize(919, 1);
            if (id == 864 && defect == "unmarked-extra-ticket") Prize(721, 1);
            if (id == 854 && defect == "duplicate-ticket") Prize(318, 1);
            box.Tag("[/booster info]").Tag("[need material]").Int(999).Int(1).Tag("[/need material]").End();

            void Prize(int reward, int count, int weight = 10000)
            {
                box.Tag("[etc]").Int(id == 852 && defect == "wrong-draws" ? 2 : 1).Int(reward).Int(weight).Int(count);
                if (id == 851 && reward == 588 && defect == "lottery-coral") box.Int(599).Int(10000).Int(1);
                box.Tag("[/etc]");
            }
        }
        list.End();
        Action("first.stk", "[snorkeling chance item]").Tag("[server snorkeling phase]").Int(1).Int(622).End();
        var chance = Action("second.stk", defect == "wrong-action" ? "[other]" : "[snorkeling chance item]");
        if (defect == "extra-operand") chance.Int(8);
        chance.Tag("[need material]").Int(588).Int(3).Tag("[/need material]");
        if (defect != "unmarked")
        {
            chance.Tag("[server snorkeling phase]").Int(defect == "malformed" ? 4 : 2);
            if (defect != "phase-only") chance.Int(defect switch
            {
                "missing-offer" => 998, "alias-offer" => 622, "self-offer" => 318, "offer-as-ticket" => 472, _ => 624,
            });
        }
        if (defect == "duplicate") chance.Tag("[server snorkeling phase]").Int(2).Int(624);
        chance.End();
        var upgrade = Action("upgrade.stk", "[snorkeling upgrade item]");
        if (defect == "bad-upgrade") upgrade.Int(4);
        upgrade.End();
        if (defect == "duplicate-upgrade") Action("another.stk", "[snorkeling upgrade item]").End();
        if (defect == "unmarked-extra-ticket") Action("another.stk", "[snorkeling chance item]").End();
        if (defect == "ambiguous") Action("another.stk", "[snorkeling chance item]").Tag("[server snorkeling phase]").Int(2).Int(625).End();
        if (defect == "missing-event") return b;

        var table = b.AddScript("event/chn_event", "chn_snorkeling.evt");
        foreach (var field in new[] { "mask probability", "mask probability equip avatar" })
        {
            var outfit = field.EndsWith("avatar", StringComparison.Ordinal);
            // Native row order is immaterial. Equipment level and fish number are explicit.
            for (var fish = 4; fish >= 1; fish--)
            {
                if (defect == "missing-mask" && outfit && fish == 4) continue;
                table.Tag($"[{field}]").Int(defect == "duplicate-mask" && outfit && fish == 4 ? 1 : fish);
                for (var level = 0; level <= 4; level++)
                {
                    var weight = level == 0 ? 0 : fish switch { 1 => outfit ? 100 : 1000, 4 when outfit => 900, _ => 0 };
                    if (defect == "bad-weight" && outfit && level == 4 && fish == 4) weight = -1;
                    if (defect == "bad-total" && outfit && level == 4 && fish == 4) weight = 899;
                    table.Int(defect == "bad-level" && level == 4 ? 2 : level).Int(weight);
                }
                table.Tag($"[/{field}]");
            }
        }
        table.Tag("[reward list]").Int(588).Int(2).Int(851).Int(1).Int(852).Int(1).Int(853).Int(1).Int(854).Int(1)
            .Int(defect == "mixed-coral" ? 991 : 588).Int(7).Int(861).Int(5).Int(862).Int(6).Int(863).Int(7)
            .Int(864).Int(defect == "bad-count" ? 0 : 8).Tag("[/reward list]");
        if (defect == "duplicate-rewards") table.Tag("[reward list]").Int(588).Int(7).Tag("[/reward list]");
        table.End();
        return b;

        PvfArchiveBuilder.ScriptWriter Action(string path, string name) =>
            b.AddScript("stackable", path).Tag("[stackable type]").Quoted("[waste]").Int(0).Tag("[action type]").Quoted(name);
    }

    private static void Material(PvfArchiveBuilder builder, string name, int target) =>
        builder.AddScript("stackable", name).Tag("[stackable type]").Quoted("[waste]").Int(0)
            .Tag("[action type]").Quoted("[compound item]").Int(target).End();

    private static PvfArchiveBuilder.ScriptWriter Product(PvfArchiveBuilder builder, string name, int material, int cost, int? self)
    {
        var product = builder.AddScript("stackable", name).Tag("[stackable type]").Quoted(self is null ? "[material]" : "[waste]").Int(0);
        if (self is { } target) product.Tag("[action type]").Quoted(target == 0 ? "[Red envelope item]" : "[compound item]").Int(target);
        return product.Tag("[compound need material info]").Tag("[material count]").Int(1)
            .Tag("[materials]").Int(material).Int(cost).Tag("[/materials]").Tag("[/compound need material info]");
    }

    private sealed class BuiltArchive : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"pvf-activity-{Guid.NewGuid():N}.pvf");
        public PvfArchiveProvider Provider { get; }
        internal BuiltArchive(PvfArchiveBuilder builder)
        {
            File.WriteAllBytes(path, builder.Build());
            Provider = new(new PvfContentOptions { ArchivePath = path });
        }
        public void Dispose() { Provider.Dispose(); File.Delete(path); }
    }
}
