using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Data.ExpertJobs;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>Native stamina registration and alchemist rates. Missing or invalid rows grant nothing.</summary>
internal static class PvfNativePotions
{
    internal static bool HasSelfDuration(PvfArchive archive, IReadOnlyList<PvfSection> sections) =>
        sections.Where(s => s.Name == "[stat change duration]").ToArray() is
            [{ Values: [{ Kind: PvfTokenKind.Int32, Value: > 0 }, { IsString: true } target] }]
        && archive.ResolveString(target.Value) == "myself";

    internal static IReadOnlySet<int> Stamina(PvfArchive archive)
    {
        var ids = new HashSet<int>();
        var rows = ReadList(archive, "etc/staminapotionlist_chn.etc", "stamina potion");
        foreach (var row in rows)
            if (row.Value <= 0 || !ids.Add(row.Value)) return new HashSet<int>();
        return ids;
    }

    internal static IReadOnlyDictionary<int, int> Reinforcement(PvfArchive archive)
    {
        var result = new Dictionary<int, int>();
        if (PvfExpertJobDefinitionSource.DefinitionPath(archive, ExpertJobType.Alchemist) is not { } path)
            return result;
        var rows = ReadList(archive, path, "potion info");
        if (rows.Count % 2 != 0) return result;
        var seen = new HashSet<int>();
        for (var i = 0; i < rows.Count; i += 2)
        {
            var id = rows[i].Value;
            if (!A21StackableActions.IsReinforcementPotion(id)) continue;
            var rate = rows[i + 1].Value;
            // [potion info] uses basis points. The upgrade service uses parts per 100,000.
            if (seen.Add(id) && rate is > 0 and <= 10_000) result[id] = rate * 10;
            else result.Remove(id);
        }
        return result;
    }

    private static IReadOnlyList<PvfToken> ReadList(PvfArchive archive, string path, string name)
    {
        var sections = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.Sections ?? [];
        var open = $"[{name}]";
        var close = $"[/{name}]";
        IReadOnlyList<PvfToken>? values = null;
        for (var i = 0; i < sections.Count; i++)
        {
            if (sections[i].Name == close) return [];
            if (sections[i].Name != open) continue;
            if (values is not null || sections[i].Values.Any(t => t.Kind != PvfTokenKind.Int32)
                || i + 1 == sections.Count || sections[i + 1].Name != close || sections[i + 1].Values.Count != 0)
                return [];
            values = sections[i++].Values;
        }
        return values ?? [];
    }
}
