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
        Assert.Equal(43, Decide(86, 40, 2).PointsAfter);
        Assert.Equal(3, Decide(86, 0, 8).PointsAfter);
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
        Assert.Equal(20, result.PointsAfter);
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

    private static ItemMakingDecision Decide(int characterLevel, int points, int difficulty = 8) =>
        ItemMakingRuleService.Decide(Table, 0, difficulty, characterLevel, points, false, n => n - 1);
}
