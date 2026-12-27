using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Inventory;

namespace Dfo.Server.Infrastructure.Content;

internal sealed record RecipeInspection(string Path, IReadOnlyList<PvfSection> Fields,
    RecipePlan? Plan, string? Diagnostic);

internal sealed partial class PvfRecipeContentSource
{
    // Contains only drawing fields. Product-owned costs, profession and event tables have their own grammar.
    private static readonly HashSet<string> DrawingFields = new(StringComparer.Ordinal)
    {
        "[name]", "[name2]", "[explain]", "[flavor text]", "[icon]", "[icon mark]", "[field image]", "[move wav]",
        "[price]", "[value]", "[grade]", "[weight]", "[rarity]", "[attach type]", "[stack limit]", "[creation rate]",
        "[usable job]", "[minimum level]", "[cool time]", "[npc gift disallowance]", "[daily purchase limit]",
        "[stackable type]", "[item category]", "[sub type]", "[string data]", "[monster card id]",
        "[int data]", "[input item]", "[output item]", "[need skill]", "[minimum itemmaking level]", "[need material]",
        "[impossible contents]", "[bead item]", "[expertjob only]", "[success rate]", "[fail output]", "[broadcast type]",
        "[maintain ability]", "[use 2nd upgrade table]", "[custom upgrade type]", "[action type]",
        "[recipe success ppm]", "[recipe disjointer level]", "[recipe primary item]", "[recipe remove enchant]",
        "[recipe remove forging]", "[recipe adjustment table]", "[recipe mode]"
    };

    // Inspection uses the same compiler as execution. Keep the original ordered tokens for offline tooling only.
    internal RecipeInspection Inspect(int id)
    {
        lock (gate)
        {
            var archive = provider.Archive;
            PathsIndex(archive);
            if (!paths.TryGetValue(id, out var relative))
                return new("", [], null, $"missing: stackable/stackable.lst #{id}");
            var path = "stackable/" + relative;
            var fields = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.Sections;
            if (fields is null) return new(path, [], null, "missing: " + path);
            if (!cache.TryGetValue(id, out var plan)) cache[id] = plan = Read(id);
            if (plan is not null) return new(path, fields, plan, null);
            return new(path, fields, null, FieldIssue(archive, fields) ?? Unresolved(archive, fields, id));
        }
    }

    public string? ExplainRejection(int drawingId) => Inspect(drawingId).Diagnostic;

    private string Unresolved(PvfArchive archive, IReadOnlyList<PvfSection> fields, int recipeId)
    {
        if (fields.Any(f => f.Name is "[compound need material info]" or "[action type]"))
            return "unresolved: [action type] / [compound need material info] linkage or event";
        PathsIndex(archive);
        var recipe = new RecipeFields(archive, fields);
        if (!recipe.TryMaking(out _)) return "invalid: [minimum itemmaking level]";
        var materials = recipe.Inputs();
        var outputs = recipe.Products();
        if (outputs.Length != 1) return "unsupported: exactly one product required";
        foreach (var row in materials.Where(x => x.ItemId != 0).Concat(outputs))
        {
            var isPiece = equipment.TryGetValue(row.ItemId, out var template);
            var isStack = paths.TryGetValue(row.ItemId, out var path);
            if (!isPiece && !isStack) return $"missing template: {row.ItemId}";
            if (isPiece && isStack) return $"ambiguous template: {row.ItemId}";
            if (archive.FindFile(isPiece ? template! : "stackable/" + path) < 0)
                return $"missing script: {row.ItemId}";
        }
        foreach (var group in materials.GroupBy(x => x.ItemId))
        {
            var total = group.Sum(x => (long)x.Count);
            if (equipment.ContainsKey(group.Key) && total != 1)
                return $"invalid equipment quantity: {group.Key}";
            if (total > int.MaxValue)
                return $"input quantity overflow: {group.Key}";
        }
        if (materials.Any(x => x.ItemId == 0) && reservedProduction.Value.Contains(recipeId))
            return "external: NPC production menu";
        var pieces = materials.Count(x => x.ItemId != 0 && equipment.ContainsKey(x.ItemId));
        if (pieces > 1 && !recipe.Has("[recipe primary item]")) return "missing: [recipe primary item]";
        if (!recipe.MatchesMode(pieces > 0))
            return "conflict: [recipe mode] and equipment inputs";
        if (pieces > 0 && !equipment.ContainsKey(outputs[0].ItemId))
            return "unsupported: equipment input requires an equipment transformation";
        if (pieces > 0)
            return "unresolved: equipment roles, policy, adjustment table or source/target pair";
        if (fields.Any(f => f.Name is "[maintain ability]" or "[use 2nd upgrade table]" or "[custom upgrade type]" or "[recipe adjustment table]"))
            return "unresolved: equipment policy, adjustment table or source/target pair";
        return "unresolved: input/output template, instance selection or unsupported combination";
    }

    private static bool ValidRecipeFields(PvfArchive archive, IReadOnlyList<PvfSection> sections) =>
        FieldIssue(archive, sections) is null;

    internal static string? FieldIssue(PvfArchive archive, IReadOnlyList<PvfSection> sections)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? previous = null;
        foreach (var section in sections)
        {
            var key = section.Name;
            if (key.StartsWith("[/", StringComparison.Ordinal))
            {
                if (previous != key.Remove(1, 1) || section.Values.Count != 0) return "invalid closing field: " + key;
                previous = null;
                continue;
            }
            previous = key;
            if (!DrawingFields.Contains(key)) return "unknown field: " + key;
            if (!seen.Add(key)) return "duplicate field: " + key;
        }

        IReadOnlyList<PvfToken>? Values(string key) => sections.FirstOrDefault(f => f.Name == key)?.Values;
        string? Text(string key) => Values(key) is [{ IsString: true } t] ? archive.ResolveString(t.Value) : null;
        if (Values("[stackable type]") is not [{ IsString: true } type, { Kind: PvfTokenKind.Int32 } code]
            || archive.ResolveString(type.Value) != "[recipe]") return "not a drawing: [stackable type]";
        if (code.Value is not (0 or 1 or 2 or 5)) return $"unsupported: [recipe] {code.Value}";
        if (seen.Contains("[recipe mode]") && Text("[recipe mode]") is not ("direct" or "transform"))
            return "invalid: [recipe mode]";
        if (seen.Contains("[string data]") && Text("[string data]") is not
            ("[craftmanship]" or "[weaving]" or "[machinary]" or "[enchant]" or "[chemistry]"))
            return "unsupported: [string data]";
        if (seen.Contains("[impossible contents]") && Text("[impossible contents]") != "gift")
            return Text("[impossible contents]") == "enable" ? "disabled: [impossible contents] enable" : "invalid: [impossible contents]";
        if (seen.Contains("[action type]")) return "external: [action type] " + Text("[action type]");
        if (Values("[need skill]") is { Count: > 0 } || seen.Overlaps(["[expertjob only]", "[bead item]", "[sub type]"]))
            return "external: [need skill] / profession catalogue or selection required";
        if (seen.Contains("[item category]") && Text("[item category]") is not ("event" or "use 2nd upgrade table")
            && !(code.Value == 0 && Values("[item category]") is { Count: 0 } && seen.Contains("[input item]")))
            return "unsupported: [item category] " + Text("[item category]");
        if (seen.Contains("[monster card id]") && Values("[monster card id]") is not [{ Kind: PvfTokenKind.Int32, Value: 0 }])
            return "unsupported: [monster card id]";
        if (seen.Contains("[int data]"))
        {
            if (seen.Overlaps(["[input item]", "[output item]"])) return "conflict: [int data] and explicit rows";
            var data = Values("[int data]")!;
            if (data.Count < 7 || data.Any(t => t.Kind != PvfTokenKind.Int32)
                || data[0].Value is < 1 or > 64 || data.Count != data[0].Value * 2 + 5
                || data[^4].Value != 1 || data[^1].Value != 0)
                return "unsupported: [int data] length, output count or conditional tail";
            if (data[^3].Value <= 0 || data[^2].Value <= 0) return "invalid: [int data] product";
            for (var i = 1; i < data.Count - 4; i += 2)
                if (data[i].Value < 0 || data[i + 1].Value <= 0) return "invalid: [int data] id or quantity";
        }
        foreach (var name in new[] { "[input item]", "[output item]", "[fail output]" })
        {
            if (name != "[fail output]" && seen.Contains("[int data]")) continue;
            var rows = Values(name);
            if (rows is null && name == "[fail output]") continue;
            if (rows is null || rows.Count is 0 or > 128 || rows.Count % 2 != 0
                || rows.Any(t => t.Kind != PvfTokenKind.Int32))
                return "invalid pairs: " + name;
            var ids = new HashSet<int>();
            for (var i = 0; i < rows.Count; i += 2)
            {
                if (name != "[input item]" && !ids.Add(rows[i].Value)) return "duplicate item: " + name;
                if (rows[i].Value < 0 || rows[i].Value == 0 && name != "[input item]" || rows[i + 1].Value <= 0)
                    return "invalid id or quantity: " + name;
            }
        }
        if (seen.Contains("[success rate]") && seen.Contains("[recipe success ppm]"))
            return "conflict: [success rate] and [recipe success ppm]";
        if (seen.Contains("[fail output]") && !seen.Overlaps(["[success rate]", "[recipe success ppm]"]))
            return "missing probability: [fail output]";
        if (seen.Contains("[maintain ability]") && seen.Overlaps(["[custom upgrade type]", "[recipe adjustment table]", "[use 2nd upgrade table]"]))
            return "conflict: [maintain ability] and adjustment";
        foreach (var (name, min, max) in ScalarLimits)
            if (seen.Contains(name) && (Values(name) is not [{ Kind: PvfTokenKind.Int32 } t] || t.Value < min || t.Value > max))
                return "invalid scalar: " + name;
        return null;
    }

    private static readonly (string, int, int)[] ScalarLimits =
    [
        ("[success rate]", 0, 10000), ("[recipe success ppm]", 0, 1000000), ("[broadcast type]", 0, 1),
        ("[recipe primary item]", 1, int.MaxValue), ("[recipe disjointer level]", 1, 11),
        ("[recipe remove enchant]", 0, 1), ("[recipe remove forging]", 0, 1),
        ("[recipe adjustment table]", 1, 2), ("[minimum level]", 0, 255)
    ];
}
