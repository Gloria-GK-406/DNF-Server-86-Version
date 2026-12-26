using System.Collections.Immutable;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

internal static class PvfDungeonWarpParser
{
    public static MazeDefinition WithSeizeMoneyBoss(IReadOnlyList<PvfSection> sections, MazeDefinition maze,
        IReadOnlyDictionary<MazeCell, IReadOnlyList<int>> declaredMaps)
    {
        // A21 cinematic 19062 sends the absolute target (7,1) before the first boss dies.
        if (maze.BossCandidates is not [var boss] || boss != new MazeCell(7, 0)
            || !maze.Cells.TryGetValue(boss, out var room) || room.BossMapCandidates is not [17136]
            || Read(sections, maze.Width, maze.Height) is not [(var source, var target)]
            || source != boss || target != new MazeCell(7, 1) || maze.Cells.ContainsKey(target)
            || !declaredMaps.TryGetValue(target, out var maps) || maps is not [17146])
            throw new InvalidDataException("Seize Money requires its declared isolated boss destination.");
        return maze with
        {
            Cells = maze.Cells.ToImmutableDictionary().Add(target,
                new DungeonCellDefinition(DungeonPathDirection.None, maps, []) { HasDeclaredConnections = false }),
            SeizeMoneyHiddenBoss = target,
        };
    }

    public static ImmutableArray<(MazeCell? Source, MazeCell Target)> Read(
        IReadOnlyList<PvfSection> sections, byte width, byte height)
    {
        var result = ImmutableArray.CreateBuilder<(MazeCell?, MazeCell)>();
        var active = false;
        var seen = false;
        var pending = false;
        MazeCell? source = null;
        foreach (var section in sections)
        {
            switch (section.Name)
            {
                case "[warp map condition]":
                    if (active || seen) throw new InvalidDataException("Repeated dungeon warp block.");
                    active = seen = true;
                    break;
                case "[/warp map condition]" when active:
                    if (pending) throw new InvalidDataException("Dungeon warp has no destination.");
                    active = false;
                    break;
                case "[source grid pos]" when active:
                    if (pending) throw new InvalidDataException("Dungeon warp has a second source before its destination.");
                    source = Coordinate(section, width, height, wildcard: true);
                    pending = true;
                    break;
                case "[dest grid pos]" when active:
                    if (!pending) throw new InvalidDataException("Dungeon warp has no source.");
                    result.Add((source, Coordinate(section, width, height, wildcard: false)!.Value));
                    pending = false;
                    break;
                default:
                    if (active) throw new InvalidDataException($"Unknown dungeon warp declaration {section.Name}.");
                    break;
            }
        }
        if (active || pending || result.Count == 0) throw new InvalidDataException("Incomplete dungeon warp block.");
        return result.ToImmutable();
    }

    private static MazeCell? Coordinate(PvfSection section, byte width, byte height, bool wildcard)
    {
        if (section.Values is not [{ Kind: PvfTokenKind.Int32, Value: var x }, { Kind: PvfTokenKind.Int32, Value: var y }])
            throw new InvalidDataException("Dungeon warp position requires two integers.");
        if (wildcard && x == -1 && y == -1) return null;
        if (x < 0 || x >= width || y < 0 || y >= height)
            throw new InvalidDataException($"Dungeon warp coordinate ({x},{y}) is outside its maze.");
        return new MazeCell((byte)x, (byte)y);
    }
}
