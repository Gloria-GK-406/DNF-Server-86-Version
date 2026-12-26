using System.Collections.Immutable;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

internal static class PvfSpecialDungeonModule
{
    private const string Path = "etc/gamemode/specialdungeonmodule.etc";

    public static void Apply(PvfArchive archive, int dungeonId, List<MazeDefinition> mazes)
    {
        var (group, field) = dungeonId switch
        {
            2007 => ("time crack", "[InvincibleMonster]"),
            2009 => ("seal forest", "[add buff]"),
            _ => throw new ArgumentOutOfRangeException(nameof(dungeonId)),
        };
        var section = PvfDocument.Open(archive, Path).Sections.SkipWhile(s => s.Name != $"[{group}]")
            .Skip(1).TakeWhile(s => s.Name != $"[/{group}]").FirstOrDefault(s => s.Name == field)
            ?? throw new InvalidDataException($"Missing {group} {field} in {Path}.");
        if (dungeonId == 2007)
        {
            var codes = PvfField.Int32List(field).Decode(archive, section.Values, Path).ToImmutableHashSet();
            if (codes.Count == 0 || codes.Any(code => code <= 0))
                throw new InvalidDataException($"Invalid {field} in {Path}.");
            for (var i = 0; i < mazes.Count; i++)
                mazes[i] = mazes[i] with { InvincibleMonsterCodes = codes };
            return;
        }

        // Two notice fragments and a colour follow each monster/buff pair. Colours can contain spaces.
        var rows = section.Values;
        var buffs = ImmutableDictionary.CreateBuilder<int, int>();
        if (rows.Count == 0 || rows.Count % 5 != 0)
            throw new InvalidDataException($"Incomplete {field} in {Path}.");
        for (var i = 0; i < rows.Count; i += 5)
        {
            if (rows[i] is not { Kind: PvfTokenKind.Int32, Value: > 0 } monster
                || rows[i + 1] is not { Kind: PvfTokenKind.Int32, Value: > 0 } buff
                || rows[i + 2].Kind != PvfTokenKind.QuotedString || rows[i + 3].Kind != PvfTokenKind.QuotedString
                || rows[i + 4].Kind != PvfTokenKind.QuotedString || !buffs.TryAdd(monster.Value, buff.Value))
                throw new InvalidDataException($"Invalid {field} row in {Path}.");
        }
        var frozen = buffs.ToImmutable();
        for (var i = 0; i < mazes.Count; i++)
            mazes[i] = mazes[i] with { BuffByMonsterCode = frozen };
    }
}
