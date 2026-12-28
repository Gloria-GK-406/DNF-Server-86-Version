using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Raids;
using Dfo.Server.Application.World;
using Dfo.Server.Data.World;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game.DungeonEntry;
using Dfo.Server.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Protocol.Tests.Game.DungeonEntry;

public sealed class AntonEnergyMapTests
{
    [PvfFact]
    public async Task Energy_corners_resolve_to_four_loadable_raid_hatcheries()
    {
        using var provider = new PvfArchiveProvider(new PvfContentOptions());
        var raid = new PvfAntonRaidContentSource(provider).Load();
        var rules = new DungeonStructureRuleService(
            new PvfDungeonDefinitionSource(provider, NullLogger<PvfDungeonDefinitionSource>.Instance),
            new PvfDungeonMapDefinitionSource(provider), TestRequired.NoQuests);
        var energy = await rules.ResolveAsync(218, DungeonEntryFacts.None, 1, default);
        Assert.NotNull(energy);
        var corners = new (MazeCell Cell, int Target, int FirstRoom)[]
        {
            (new(3, 0), 221, 17183), (new(3, 4), 222, 17186),
            (new(0, 4), 223, 17187), (new(0, 0), 224, 17190),
        };
        foreach (var (cell, target, firstRoom) in corners)
        {
            Assert.Equal(target, AntonRaidRuleService.HatcheryAt(Assert.Single(energy.Cells[cell].MapCandidates)));
            Assert.Contains(target, raid.Hatcheries);
            var rule = Assert.Single(raid.Phases[1].Maps, map => map.DungeonId == target);
            var layout = await rules.ResolveAsync(target, DungeonEntryFacts.None with { Difficulty = rule.Difficulty }, 1, default);
            Assert.NotNull(layout);
            Assert.Equal(firstRoom, layout.StartRoomMapId);
            Assert.NotEmpty(DungeonEntryPayloadCodec.EncodeDungeonInfo(layout, rule.Difficulty));
        }
    }

    [PvfFact]
    public async Task Energy_icons_match_first_visit_spawns_and_do_not_reroll()
    {
        using var provider = new PvfArchiveProvider(new PvfContentOptions());
        var rules = new DungeonStructureRuleService(
            new PvfDungeonDefinitionSource(provider, NullLogger<PvfDungeonDefinitionSource>.Instance),
            new PvfDungeonMapDefinitionSource(provider), TestRequired.NoQuests);
        MazeCell[] batteries = [new(1, 0), new(0, 1), new(2, 1), new(1, 2), new(0, 3), new(1, 3), new(2, 3), new(2, 4)];
        MazeCell[] tomeru = [new(1, 4), new(1, 1), new(2, 0), new(3, 3)];
        var seen = new HashSet<MazeCell>();
        for (var seed = 0; seed < 24; seed++)
        {
            var layout = await rules.ResolveAsync(218, DungeonEntryFacts.None, seed, default);
            Assert.NotNull(layout);
            var info = DungeonEntryPayloadCodec.EncodeDungeonInfo(layout, DungeonDifficulty.Normal);
            Assert.Equal(2, info[11]);
            var offset = 12;
            var expected = new Dictionary<MazeCell, (int Template, int Mode)>();
            ReadGroup(5, batteries, 18865, 1);
            ReadGroup(1, tomeru, 58530, 0);
            Assert.Equal(1, BitConverter.ToUInt16(info, offset));
            Assert.Equal(20, info.Length - offset);
            foreach (var cell in batteries.Concat(tomeru))
            {
                var map = layout.Cells[cell].MapCandidates.Single();
                var run = new DungeonRunState(layout, cell, map, new HashSet<MazeCell> { cell },
                    DateTimeOffset.UnixEpoch, CurrentCellState: DungeonCellSeed.CompleteEmpty(cell, map).Snapshot());
                var first = DungeonEntryPayloadCodec.EncodeStartMap(run, true, [], 1, []);
                if (expected.TryGetValue(cell, out var item))
                {
                    Assert.Equal(new byte[] { 1, 1 }, first[^23..^21]);
                    Assert.Equal(new[] { 459, 256, item.Template, 100, item.Mode },
                        Enumerable.Range(0, 5).Select(i => BitConverter.ToInt32(first, first.Length - 21 + 4 * i)));
                }
                else Assert.Equal(23, first.Length);
                Assert.Equal(23, DungeonEntryPayloadCodec.EncodeStartMap(run, false, [], 1, []).Length);
            }
            var again = await rules.ResolveAsync(218, DungeonEntryFacts.None, seed, default);
            Assert.Equal(info, DungeonEntryPayloadCodec.EncodeDungeonInfo(again!, DungeonDifficulty.Normal));

            void ReadGroup(int count, MazeCell[] candidates, int template, int mode)
            {
                Assert.Equal(count, (int)info[offset++]);
                for (var i = 0; i < count; i++)
                {
                    var cell = new MazeCell(info[offset++], info[offset++]);
                    Assert.Contains(cell, candidates);
                    expected.Add(cell, (template, mode));
                    seen.Add(cell);
                }
            }
        }
        Assert.Equal(12, seen.Count);
    }
}
