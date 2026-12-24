using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>
/// Shared PVF job display names, skill names, and block-scoped <c>[skill levelup]</c> reader used by both the
/// catalog index and static tooltips so gender-paired classes keep one vocabulary.
/// </summary>
internal static class PvfJobSkillVocabulary
{
    // Sex of each job, used only to tell apart jobs whose growtype name is the same word (e.g. 鬼剑士, 格斗家).
    private static readonly Dictionary<string, bool> Male = new(StringComparer.Ordinal)
    {
        ["swordman"] = true, ["at swordman"] = false, ["fighter"] = false, ["at fighter"] = true, ["gunner"] = true,
        ["at gunner"] = false, ["mage"] = false, ["at mage"] = true, ["priest"] = true, ["thief"] = false,
        ["knight"] = false, ["demonic lancer"] = true, ["demonic swordman"] = true, ["creator mage"] = false,
    };

    internal static string Unbracket(string value) =>
        value.Replace("`", "", StringComparison.Ordinal).Trim().Trim('[', ']').Trim().ToLowerInvariant();

    // character.lst -> each .chr: its [job] token and the first word of [growtype name] (the base class name).
    internal static Dictionary<string, string> LoadJobs(PvfArchive archive)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (archive.FindFile("character/character.lst") < 0) return names;
        foreach (var (_, relative) in PvfListFile.Read(archive, "character/character.lst"))
        {
            var path = "character/" + relative;
            if (archive.FindFile(path) < 0) continue;
            var sections = PvfDocument.Open(archive, path).Sections;
            var job = sections.FirstOrDefault(s => s.Name == "[job]")?.Values.FirstOrDefault(v => v.IsString);
            var growtype = sections.FirstOrDefault(s => s.Name == "[growtype name]")?.Values.FirstOrDefault(v => v.IsString);
            if (job is not { } jobToken || growtype is not { } nameToken) continue;
            var name = archive.ResolveString(nameToken.Value).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (name is not null) names.TryAdd(Unbracket(archive.ResolveString(jobToken.Value)), name);
        }
        foreach (var group in names.GroupBy(pair => pair.Value).Where(group => group.Count() > 1).ToArray())
            foreach (var (job, name) in group)
                if (Male.TryGetValue(job, out var male)) names[job] = name + (male ? "（男）" : "（女）");
        return names;
    }

    // Maps normalized [job] key (e.g. "fighter", "at fighter") to its skill list path under skill/.
    internal static Dictionary<string, string> LoadSkillListPaths(PvfArchive archive)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (archive.FindFile("character/character.lst") < 0 || archive.FindFile("skill/skilllist.lst") < 0) return result;
        var skillLists = PvfListFile.Paths(archive, "skill/skilllist.lst", PvfListDuplicates.First, "skill/");
        foreach (var (jobId, relative) in PvfListFile.Read(archive, "character/character.lst"))
        {
            if (!skillLists.TryGetValue(jobId, out var listPath)) continue;
            var charPath = "character/" + relative;
            if (archive.FindFile(charPath) < 0) continue;
            var job = PvfDocument.Open(archive, charPath).Sections
                .FirstOrDefault(s => s.Name == "[job]")?.Values.FirstOrDefault(v => v.IsString);
            if (job is { } token) result.TryAdd(Unbracket(archive.ResolveString(token.Value)), listPath);
        }
        return result;
    }

    internal static string? ReadSkillName(PvfArchive archive, string skillPath)
    {
        var document = PvfDocument.TryOpen(archive, skillPath, PvfPreamble.Ignore)?.AtRoot();
        var section = document?.Sections.FirstOrDefault(s => s.Name == "[name]");
        if (section is null) return null;
        var parts = section.Values.Where(v => v.IsString).Select(v => archive.ResolveString(v.Value)).ToArray();
        var text = parts.Length > 0 ? string.Concat(parts).Trim() : "";
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Yields direct child sections inside <paramref name="blockName"/> (such as <c>[enchant]</c>), skipping nested
    /// blocks like <c>[if]..[/if]</c> and <c>[then]..[/then]</c> so conditional triggers do not leak as static stats.
    /// </summary>
    internal static IEnumerable<PvfSection> DirectChildSections(IReadOnlyList<PvfSection> allSections, string blockName)
    {
        var blockClosing = "[/" + blockName[1..];
        var closingNames = allSections.Where(section => section.Name.StartsWith("[/", StringComparison.Ordinal))
            .Select(section => section.Name).ToHashSet(StringComparer.Ordinal);
        if (!closingNames.Contains(blockClosing)) yield break;

        var blocks = new Stack<string>();
        foreach (var section in allSections)
        {
            if (blocks.TryPeek(out var expected) && section.Name == expected)
            {
                blocks.Pop();
                continue;
            }
            if (blocks.Count == 1 && blocks.Peek() == blockClosing)
                yield return section;
            var closing = "[/" + section.Name[1..];
            if (closingNames.Contains(closing)) blocks.Push(closing);
        }
    }

    internal static List<(string JobKey, int SkillId, int Delta)> ReadSkillLevelups(PvfArchive archive,
        IEnumerable<PvfSection> sections)
    {
        var entries = new List<(string, int, int)>();
        foreach (var section in sections)
        {
            if (section.Name != "[skill levelup]") continue;
            var values = section.Values;
            for (var i = 0; i + 2 < values.Count; i += 3)
            {
                if (!values[i].IsString || values[i + 1].Kind != PvfTokenKind.Int32 || values[i + 2].Kind != PvfTokenKind.Int32)
                    continue;
                var jobKey = Unbracket(archive.ResolveString(values[i].Value));
                if (jobKey.Length > 0) entries.Add((jobKey, values[i + 1].Value, values[i + 2].Value));
            }
        }
        return entries;
    }

    internal static string[]? ResolveJobNames(IEnumerable<string> jobKeys, IReadOnlyDictionary<string, string> jobs)
    {
        var resolved = jobKeys
            .Where(key => key != "all")
            .Select(key => jobs.TryGetValue(key, out var name) ? name : key)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return resolved.Length == 0 ? null : resolved;
    }
}
