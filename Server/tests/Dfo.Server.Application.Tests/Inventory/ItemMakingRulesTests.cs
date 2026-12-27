using System.Collections.Immutable;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game.StateSynchronization;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class ItemMakingRulesTests
{
    private static readonly ItemMakingTable Table = new(
        [new(0, 1), new(20, 20), new(40, 30), new(60, 40), new(80, 50), new(100, 60), new(120, 70), new(140, 80)],
        1, 3, 2, Enumerable.Range(1, 8).ToImmutableDictionary(x => x, x =>
            new ItemMakingUpgrade(new((byte)(x + 3), (byte)(x + 5), 9700), new(6, 12, 300))));

    [Fact]
    public void Item_making_requires_both_thresholds_and_stops_at_eight()
    {
        for (var i = 1; i < Table.Levels.Length; i++)
        {
            var row = Table.Levels[i];
            Assert.Equal(i, Decide(row.CharacterLevel - 1, row.Points).Level);
            Assert.Equal(i, Decide(row.CharacterLevel, row.Points - 1).Level);
            Assert.Equal(i + 1, Decide(row.CharacterLevel, row.Points).Level);
        }
        Assert.Null(Decide(86, 140).Change);
        Assert.Equal(180, Decide(86, 180).PointsAfter);
    }

    [Fact]
    public void Gain_stops_at_the_blocked_threshold_and_resumes_on_level_up()
    {
        var partial = Decide(19, 19);
        Assert.Equal(20, partial.PointsAfter);
        Assert.Equal(new ItemMakingChange(0, 1, ItemMakingStatus.Gained), partial.Change);
        Assert.Equal(ItemMakingStatus.CharacterLevelLimit, Decide(19, 20).Change!.Status);
        Assert.Equal(23, Decide(20, 20).PointsAfter);
        Assert.Equal(140, Decide(86, 139).PointsAfter);
        Assert.Equal(41, Decide(86, 38).PointsAfter);
        Assert.Equal(ItemMakingStatus.DrawingTooLow, Decide(86, 40, 1).Change!.Status);
        Assert.Equal(42, Decide(86, 40, 2).PointsAfter);
        Assert.Equal(5, Decide(86, 0, 2).PointsAfter);
    }

    [Theory]
    [InlineData(2, 3, 5)]
    [InlineData(1, 2, 3)]
    [InlineData(0, 1, 2)]
    public void Relative_level_sets_both_gain_endpoints(int offset, int minimum, int maximum)
    {
        ItemMakingRoll Roll(int value) =>
            ItemMakingRuleService.Decide(Table, 0, 3 + offset, 86, 60, false, n => value == 0 ? 0 : n - 1);
        Assert.Equal(60 + minimum, Roll(0).PointsAfter);
        Assert.Equal(60 + maximum, Roll(1).PointsAfter);
    }

    [Fact]
    public void Refusal_reports_the_actual_threshold_and_effective_level_after_character_cap()
    {
        ItemMakingRoll Roll(int characterLevel) =>
            ItemMakingRuleService.Decide(Table, 7, 8, characterLevel, 140, false, _ => 0);
        var error = Assert.Throws<OpeningRejectedException>(() => Roll(69));
        Assert.Equal(new ItemMakingLevelShortfall(7, 7, 6), error.LevelShortfall);
        Assert.Equal(7, Roll(70).Level);
    }

    [Fact]
    public void Only_new_ordinary_equipment_enforces_the_limit()
    {
        for (byte category = 0; category < 11; category++)
        {
            ItemMakingRoll Roll(bool conversion) =>
                ItemMakingRuleService.Decide(Table, category, 3, 86, 0, false, n => 0, conversion);
            if (category < 9)
            {
                var error = Assert.Throws<OpeningRejectedException>(() => Roll(false));
                Assert.Equal(OpeningRejection.ItemMakingLevelTooLow, error.Reason);
                Assert.Equal(new ItemMakingLevelShortfall(category, 2, 1), error.LevelShortfall);
            }
            else Assert.Equal(1, Roll(false).PointsAfter);
            Assert.Equal(1, Roll(true).PointsAfter);
            Assert.Equal(default, Roll(true).Bonus);
        }
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(1, 5, 100, 30)]
    [InlineData(2, 10, 200, 50)]
    [InlineData(3, 15, 400, 65)]
    [InlineData(4, 20, 500, 80)]
    [InlineData(7, 20, 500, 80)]
    public void Bonus_changes_the_band_boundary_without_raising_the_cap(int difference, int saving, int weight, int floor)
    {
        ItemMakingRoll Roll(int roll)
        {
            var rolls = new Queue<int>([roll, 0, 0]);
            return ItemMakingRuleService.Decide(Table, 0, 8 - difference, 86, 140, true, n => rolls.Dequeue());
        }
        var rare = Roll(9700 - weight);
        Assert.Equal(new CraftMasteryBonus(saving, weight, floor), rare.Bonus);
        Assert.Equal(6, rare.Upgrade);
        Assert.Equal(11, Roll(9699 - weight).Upgrade);
        Assert.Null(rare.Change);
    }

    [Theory]
    [InlineData(999999993, 999999995)]
    [InlineData(999999998, 999999998)]
    public void Max_mastery_resolves_the_net_debit_and_quality_before_settlement(int seed, int expected)
    {
        var roll = Decide(86, 140, 1);
        Assert.True(roll.RequiresQualitySeed);
        var decision = ItemMakingRuleService.ResolveRewards(roll, [new(3134, 2), new(3050, 10), new(3134, 3)], seed);
        Assert.Equal([new RecipeAmount(3134, 4), new RecipeAmount(3050, 10)], decision.NetCosts.ToArray());
        Assert.Equal(1, decision.MaterialsSaved);
        Assert.Equal(expected, decision.QualitySeed);
        Assert.Null(decision.Change);
    }

    [Theory]
    [InlineData(0, 8, false)]
    [InlineData(0, 1, true)]
    [InlineData(9, 1, false)]
    [InlineData(10, 1, false)]
    public void No_mastery_bonus_preserves_the_full_debit_and_leaves_quality_unspecified(byte category, int difficulty, bool conversion)
    {
        var roll = ItemMakingRuleService.Decide(Table, category, difficulty, 86, 140, false, _ => 0, conversion);
        Assert.False(roll.RequiresQualitySeed);
        ImmutableArray<RecipeAmount> required = [new(3037, 100)];
        var decision = ItemMakingRuleService.ResolveRewards(roll, required, null);
        Assert.Equal(required, decision.NetCosts);
        Assert.Equal(0, decision.MaterialsSaved);
        Assert.Null(decision.QualitySeed);
    }

    [Fact]
    public void Only_ordinary_components_are_discounted_and_quality_preserves_higher_bands()
    {
        var bonus = CraftMasteryBonus.ForDifference(4);
        foreach (var id in new[] { 3037, 3134, 3141, 3152, 3160, 3166, 3174 })
            Assert.Equal(10, bonus.NetCost(new(id, 12)).Count);
        foreach (var id in new[] { 3050, 3161, 3164, 3262, 10093972, 10087140 })
            Assert.Equal(100, bonus.NetCost(new(id, 100)).Count);
        foreach (var (floor, tier) in new[] { (30, 1), (50, 2), (65, 3), (80, 3) })
        {
            Assert.Equal(EquipmentQualitySeeds.FixedFor(tier), EquipmentQualitySeeds.WithFloor(999999993, floor));
            Assert.Equal(999999998, EquipmentQualitySeeds.WithFloor(999999998, floor));
        }
    }

    [Theory]
    [InlineData(9699, 0, 4)]
    [InlineData(9699, 2998, 6)]
    [InlineData(9700, 0, 6)]
    [InlineData(9999, 6998, 12)]
    public void Upgrade_uses_level_before_gain_and_two_separate_draws(int group, int position, int expected)
    {
        var rolls = new Queue<int>([group, position, 0]);
        var result = ItemMakingRuleService.Decide(Table, 0, 1, 86, 19, true, limit =>
        {
            var n = rolls.Dequeue();
            Assert.InRange(n, 0, limit - 1);
            return n;
        });
        Assert.Equal(expected, result.Upgrade);
        Assert.Equal(21, result.PointsAfter);
        Assert.Empty(rolls);
    }

    [Fact]
    public void Each_category_has_a_distinct_wire_slot_and_gain_is_little_endian()
    {
        string[] names = ["weapon", "cloth", "leather", "larmor", "harmor", "plate", "amulet", "wrist", "ring", "support", "magic stone"];
        for (byte i = 0; i < names.Length; i++)
        {
            Assert.Equal(i, ItemMakingRuleService.Category(names[i]));
            var message = new ItemMakingPointMessage(new(i, 0x1234, ItemMakingStatus.Gained));
            Assert.Equal(0x160, message.Type);
            Assert.Equal(new byte[] { 0, i, 0x34, 0x12 }, message.EncodeBody());
        }
        Assert.Throws<OpeningRejectedException>(() => ItemMakingRuleService.Category("unknown"));
    }

    [SkippableFact]
    public void Live_archive_has_eight_thresholds_and_a_separate_upgrade_table()
    {
        var options = new PvfContentOptions();
        Skip.If(options.ResolveArchivePath() is null);
        using var provider = new PvfArchiveProvider(options);
        var table = new PvfItemMakingDefinitionSource(provider).Load();
        Assert.Equal(Table.Levels.ToArray(), table.Levels.ToArray());
        Assert.Equal((1, 3, 2), (table.GainBase, table.GainRange, table.LevelDifferenceLimit));
        Assert.Equal(new ItemMakingBand(4, 6, 9700), table.Upgrades[1].Common);
        Assert.Equal(new ItemMakingBand(8, 12, 500), table.Upgrades[8].Rare);
    }

    private static ItemMakingRoll Decide(int characterLevel, int points, int? difficulty = null) =>
        ItemMakingRuleService.Decide(Table, 0, difficulty ?? Math.Min(8, points / 20 + 1), characterLevel, points, false, n => n - 1);
}
