using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Events;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Testing;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfFishingArchiveTests
{
    [SkippableFact]
    public async Task Fishing_original_bait_pairs_and_exchange_species_round_trip()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var pond = Assert.IsType<FishingDefinition>(await PvfActivityStackableTests.FishingSource(provider).LoadAsync(default));
        Assert.Equal([490003446, 490003447, 490003448, 490003449], pond.Tiers.Select(t => t.BaitId));
        Assert.Equal([490003475, 490003476, 490003477, 490003478], pond.Tiers.Select(t => t.Pool.ItemId));
        Assert.Equal([490003451, 490003452, 490003453, 490003454], pond.Fish.ToArray());
        Assert.Equal([900, 1800, 3600], pond.Steps.Select(step => step.AtSeconds));
        Assert.Equal([15, 10, 5], pond.Steps.Select(step => step.Count));
        Assert.Equal((490003474, 490003466, 10002589), (pond.Can, pond.RareBag, pond.NoCatch));
        Assert.Equal([3500, 6000, 450, 50], pond.Tiers[3].Pool.Pools[1].Choices.Select(r => r.Weight));
        Assert.Equal([300, 500], pond.Tiers.Skip(2).Select(t => t.Pool.Pools[2].Choices[0].Weight));

        var shops = new PvfNpcShopDefinitionSource(provider);
        var merchant = await shops.GetShopAsync(FishingClient.MerchantNpcId, default);
        const int baitBox = 490003450;
        Assert.Contains(baitBox, merchant!.Pages.SelectMany(p => p.ItemIds));
        var cost = Assert.Single((await shops.GetItemAsync(baitBox, default))!.Materials);
        Assert.Equal((pond.Can, 100), (cost.ItemId, cost.Count));
        var packages = new PvfPackageOpeningDefinitionSource(provider, new PvfCeraShopDefinitionSource(provider),
            new PvfItemPlacementDefinitionSource(provider));
        var box = Assert.IsType<OpeningPackageDefinition>(await packages.GetAsync(baitBox, default));
        Assert.Empty(box.Diagnostics);
        Assert.Equal((0, 0, 1), (box.MaterialItemId, box.MaterialCount, box.SourceCount));
        Assert.Equal([(pond.Tiers[2].BaitId, 10), (pond.Tiers[3].BaitId, 10)],
            Assert.Single(box.Pools).Choices.Select(c => (c.Reward.ItemId, c.Reward.Count)));
    }

}

public sealed partial class PvfActivityStackableTests
{
    [Fact]
    public async Task Fishing_changed_bait_pools_and_timing_drive_starter_claims_and_exact_slot_draws()
    {
        using var file = new BuiltArchive(FishingArchive());
        var rules = FishingRules(file.Provider);
        var now = DateTimeOffset.FromUnixTimeSeconds(5000);
        var pond = Assert.IsType<FishingDefinition>(await rules.DefinitionAsync(default));
        Assert.Null((await rules.CheckAvailabilityAsync(now, default)).UnavailableReason);
        Assert.Same(pond, await rules.DefinitionAsync(default));
        Assert.Equal([531, 319, 862, 215], pond.Tiers.Select(t => t.BaitId));
        Assert.Equal([777, 523, 757, 314], pond.Tiers.Select(t => t.Pool.ItemId));
        Assert.Equal([626, 684, 107, 252], pond.Fish.ToArray());
        Assert.Equal([(531, 1), (319, 1), (862, 1)], FishingRuleService.StarterBait(pond).Select(g => (g.ItemId, g.Count)));
        Assert.Equal([12, 36, 51], pond.Steps.Select(step => step.AtSeconds));

        var state = FishingRuleService.SampleOnline(pond, new(), "a", now);
        state = FishingRuleService.SampleOnline(pond, state, "b", now.AddSeconds(12));
        state = FishingRuleService.SampleOnline(pond, state, "b", now.AddSeconds(43));
        Assert.Equal(0, state.OnlineSeconds);
        state = FishingRuleService.SampleOnline(pond, state, "b", now.AddSeconds(54));
        Assert.Null(FishingRuleService.PlanBaitClaim(pond, state));
        state = FishingRuleService.SampleOnline(pond, state, "b", now.AddSeconds(55));
        var first = FishingRuleService.PlanBaitClaim(pond, state)!.Value;
        Assert.Equal((531, 7), (first.Reward.ItemId, first.Reward.Count));
        Assert.Equal(new FishingBaitView(false, 0, 1), FishingRuleService.ProjectBait(pond, first.Next));
        Assert.Null(FishingRuleService.PlanBaitClaim(pond, first.Next));
        state = FishingRuleService.SampleOnline(pond, first.Next, "b", now.AddSeconds(81));
        var second = FishingRuleService.PlanBaitClaim(pond, state)!.Value;
        Assert.Equal((319, 5), (second.Reward.ItemId, second.Reward.Count));
        Assert.Equal(new FishingBaitView(false, 2, 2), FishingRuleService.ProjectBait(pond, second.Next));
        state = FishingRuleService.SampleOnline(pond, second.Next, "b", now.AddSeconds(111));
        Assert.Equal(51, state.OnlineSeconds);
        var last = FishingRuleService.PlanBaitClaim(pond, state)!.Value;
        Assert.Equal((862, 3), (last.Reward.ItemId, last.Reward.Count));
        Assert.Equal(new FishingBaitView(false, 0, -1), FishingRuleService.ProjectBait(pond, last.Next));
        Assert.Null(FishingRuleService.PlanBaitClaim(pond, last.Next));
        Assert.False(rules.CanSettlePond(state with { LastCatch = now }, now.AddSeconds(2)));
        Assert.True(rules.CanSettlePond(state with { LastCatch = now }, now.AddSeconds(3)));

        var bait = new ItemSnapshot { ItemId = 531, Count = 2, IsPile = true };
        foreach (var bad in new[] { bait with { ItemId = 490003446 }, bait with { ItemId = 684 },
            bait with { ItemId = 777 }, bait with { Count = 0 }, bait with { IsMirror = true },
            bait with { IsPile = false }, bait with { EquipmentLockId = 1 }, bait with { SortLockFlag = 1 },
            bait with { ExpireTime = 5000 } })
            Assert.Empty(rules.PreparePondRewards(pond, bad, now, 77));
        foreach (var (baitId, fish) in new[] { (531, 626), (319, 684), (862, 107), (215, 252) })
        {
            var draws = Enumerable.Range(0, 64)
                .Select(seed => rules.PreparePondRewards(pond, bait with { ItemId = baitId }, now, seed)).ToArray();
            Assert.All(draws, result =>
            {
                Assert.Equal(450, result[0].ItemId);
                Assert.All(result, reward => Assert.Equal(1, reward.Count));
            });
            int[] expected = baitId is 862 or 215 ? [450, fish, 907] : [450, fish];
            Assert.Equal(expected.Order(), draws.SelectMany(result => result).Select(r => r.ItemId).Distinct().Order());
            Assert.Contains(draws, result => result.Length == 1);
        }
    }

    [Fact]
    public async Task Fishing_online_order_is_data_but_the_private_bait_is_not_a_daily_gift()
    {
        using var file = new BuiltArchive(FishingArchive("reordered"));
        var source = FishingSource(file.Provider);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await source.LoadAsync(cancelled.Token));
        var pond = Assert.IsType<FishingDefinition>(await source.LoadAsync(default));
        Assert.Equal([531, 319, 862], FishingRuleService.StarterBait(pond).Select(g => g.ItemId));
        Assert.Equal([319, 531, 862], pond.Steps.Select(step => step.BaitId));
        var reward = FishingRuleService.PlanBaitClaim(pond, new(12))!.Value.Reward;
        Assert.Equal((319, 7), (reward.ItemId, reward.Count));
    }

    [Theory]
    [InlineData("missing-event")]
    [InlineData("second-season")]
    [InlineData("missing-closure")]
    [InlineData("missing-fourth")]
    [InlineData("duplicate-bait")]
    [InlineData("duplicate-pool")]
    [InlineData("active-bait")]
    [InlineData("equipment-bait")]
    [InlineData("bad-reward")]
    [InlineData("old-bait")]
    [InlineData("bad-time")]
    [InlineData("overflow")]
    [InlineData("ms-overflow")]
    [InlineData("private-reward")]
    [InlineData("repeat-reward")]
    [InlineData("wrong-music")]
    [InlineData("missing-empty")]
    [InlineData("mixed-fish-role")]
    [InlineData("can-as-bait")]
    [InlineData("bag-as-pool")]
    [InlineData("no-pool")]
    [InlineData("wrong-pool")]
    [InlineData("wrong-draw")]
    [InlineData("wrong-count")]
    [InlineData("bad-first-pair")]
    [InlineData("bad-bag-pair")]
    [InlineData("missing-third")]
    [InlineData("unrelated-catch")]
    [InlineData("missing-merchant")]
    [InlineData("duplicate-merchant")]
    [InlineData("missing-shelf")]
    [InlineData("missing-fish")]
    [InlineData("two-materials")]
    [InlineData("broken-chain")]
    [InlineData("cyclic-chain")]
    [InlineData("long-chain")]
    [InlineData("wrong-species")]
    [InlineData("stale-special")]
    public async Task Fishing_incomplete_or_conflicting_pond_cannot_open(string defect)
    {
        using var file = new BuiltArchive(FishingArchive(defect));
        var rules = FishingRules(file.Provider);
        Assert.Null(await rules.DefinitionAsync(default));
        Assert.NotNull((await rules.CheckAvailabilityAsync(DateTimeOffset.UnixEpoch, default)).UnavailableReason);
    }

    private static FishingRuleService FishingRules(PvfArchiveProvider provider)
    {
        var placements = new ItemPlacementRuleService(new PvfItemPlacementDefinitionSource(provider),
            TestRequired.Absent<IEquipmentSlotDefinitionSource>());
        var packages = new PackageOpeningRuleService(TestRequired.Absent<IPackageOpeningDefinitionSource>(), placements,
            new ItemExpirationRuleService(TestRequired.Absent<IDailyResetRuleService>()),
            TestRequired.Absent<IServiceItemRewardRuleService>());
        return new(new(17, 3), FishingSource(provider), packages, placements);
    }

    private static PvfArchiveBuilder FishingArchive(string defect = "")
    {
        var b = new PvfArchiveBuilder();
        // Even a structurally consistent replacement music-box ID is not the A21 effect.
        var music = defect == "wrong-music" ? 123 : FishingClient.MusicBox;
        const int empty = 127;
        int[] bait = [531, 319, 862, 215], pools = [777, 523, 757, 314], fish = [626, 684, 107, 252];
        b.AddScript("equipment", "equipment.lst").Int(defect == "equipment-bait" ? 531 : 663).Quoted("other.equ").End();
        var ids = b.AddScript("stackable", "stackable.lst");
        PvfArchiveBuilder.ScriptWriter Stack(int id, string type = "[material]")
        {
            ids.Int(id).Quoted($"{id}.stk");
            return b.AddScript("stackable", $"{id}.stk").Tag("[stackable type]").Quoted(type).Int(0);
        }
        Stack(music, "[auto use special buff]").End();
        if (defect != "missing-empty") Stack(empty).End();
        Stack(450).End();
        Stack(907, "[booster]").End();
        Stack(908, "[booster]").End();
        Stack(490003446).End();
        Stack(819).Tag("[need material]").Int(684).Int(1).Tag("[/need material]").End();
        for (var i = 0; i < 4; i++)
        {
            var material = Stack(bait[i]);
            if (i == 1 && defect == "active-bait") material.Tag("[action type]").Quoted("[bingo]").Int(30);
            material.End();
            var species = Stack(fish[i], i == 1 && defect == "mixed-fish-role" ? "[waste]" : "[material]");
            if (i > 0 && !(i == 1 && defect == "broken-chain"))
            {
                var previous = i == 2 && defect == "cyclic-chain" ? 252 : fish[i - 1];
                species.Tag("[need material]").Int(previous).Int(i + 1);
                if (i == 2 && defect == "two-materials") species.Int(819).Int(3);
                species.Tag("[/need material]");
            }
            if (i == 0 && defect == "long-chain") species.Tag("[need material]").Int(819).Int(1).Tag("[/need material]");
            species.End();
            if (i == 2 && defect == "no-pool") continue;
            var pool = Stack(pools[i], i == 2 && defect == "wrong-pool" ? "[material]" : "[booster]");
            pool.Tag("[booster info]").Tag("[etc]").Int(1).Int(music).Int(3).Int(1)
                .Int(defect switch { "bad-first-pair" when i == 2 => 819, "can-as-bait" => 531, _ => 450 })
                .Int(7).Int(1).Tag("[/etc]");
            pool.Tag("[etc]").Int(i == 0 && defect == "wrong-draw" ? 2 : 1)
                .Int(i == 2 && defect == "unrelated-catch" ? 819 : fish[i]).Int(4)
                .Int(i == 1 && defect == "wrong-count" ? 2 : 1).Int(empty).Int(4).Int(1).Tag("[/etc]");
            if (i > 1 && !(i == 3 && defect == "missing-third"))
                pool.Tag("[etc]").Int(1).Int(defect switch
                {
                    "bad-bag-pair" when i == 3 => 908, "bag-as-pool" => 314, _ => 907,
                }).Int(5).Int(1)
                    .Int(empty).Int(5).Int(1).Tag("[/etc]");
            pool.Tag("[/booster info]").End();
        }
        ids.End();

        if (defect != "missing-merchant")
        {
            var npcs = b.AddScript("npc", "npc.lst").Int(FishingClient.MerchantNpcId).Quoted("merchant.npc");
            if (defect == "duplicate-merchant") npcs.Int(FishingClient.MerchantNpcId).Quoted("another.npc");
            npcs.End();
        }
        b.AddScript("npc", "merchant.npc").Tag("[role]").Quoted("[item shop]").Int(FishingClient.MerchantShopId).End();
        b.AddScript("itemshop", "itemshop.lst").Int(FishingClient.MerchantShopId).Quoted("fishing.shp").End();
        var shop = b.AddScript("itemshop", "fishing.shp").Tag("[NPC]").Int(FishingClient.MerchantNpcId)
            .Tag("[sell info]").Tag("[tab]").Tag("[item list]").Int(531).Int(862).Int(819).Int(684).Int(252);
        if (defect != "missing-shelf") shop.Int(319);
        if (defect != "missing-fish") shop.Int(107);
        shop.Tag("[/item list]").Tag("[/tab]").Tag("[/sell info]").End();
        if (defect == "missing-event") return b;

        var table = b.AddScript("event/chn_event", "chn_fishing2nd.evt").Tag("[bait]");
        for (var i = 0; i < (defect == "missing-fourth" ? 3 : 4); i++)
            table.Int(i == 3 && defect == "duplicate-bait" ? 531 : bait[i])
                .Int(i == 2 && defect == "duplicate-pool" ? 523 : pools[i]);
        if (defect != "missing-closure") table.Tag("[/bait]");
        if (defect == "second-season") table.Tag("[bait]").Int(123).Int(124).Tag("[/bait]");
        table.Tag("[special fish]").Int(defect switch { "stale-special" => 490003454, "wrong-species" => 819, _ => 252 })
            .Tag("[/special fish]").Tag("[boost null item]").Int(empty).Tag("[/boost null item]")
            .Tag("[music box]").Int(music).Tag("[/music box]")
            .Tag("[process time seconds]").Int(defect == "bad-time" ? 0 : 12).Int(24)
            .Int(defect switch { "overflow" => int.MaxValue, "ms-overflow" => int.MaxValue / 1000 + 1, _ => 15 })
            .Tag("[/process time seconds]").Tag("[reward item]").Int(defect switch
            {
                "old-bait" => 490003446, "reordered" or "repeat-reward" => 319, "private-reward" => 215, _ => 531,
            }).Int(defect == "bad-reward" ? 0 : 7)
            .Int(defect == "reordered" ? 531 : 319).Int(5).Int(862).Int(3).Tag("[/reward item]").End();
        return b;
    }

    internal static PvfFishingContentSource FishingSource(PvfArchiveProvider provider) =>
        new(provider, new(provider), new PvfPackageOpeningDefinitionSource(provider,
            new PvfCeraShopDefinitionSource(provider), new PvfItemPlacementDefinitionSource(provider)),
            new PvfNpcShopDefinitionSource(provider));
}
