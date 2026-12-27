using System.Collections.Immutable;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Inventory;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>A structural projection only. Event admission, fees and actual instance transfer remain unverified.</summary>
internal sealed record InfiniteUpgradePreview(int DrawingId, int SourceEquipmentId, int TargetEquipmentId,
    int SourceLevel, int TargetLevel, int EquipmentKey, string Table, int Reinforcement, int Result, int RollPerMillion);

internal sealed partial class PvfRecipeContentSource
{
    private readonly Dictionary<string, RecipeAdjustmentTables?> customTables = new(StringComparer.Ordinal);
    private readonly Dictionary<int, InfiniteUpgradeStep?> infiniteSteps = [];

    private RecipeAdjustmentTables? ReadNamedAdjustment(PvfArchive archive, string tableName)
    {
        if (string.IsNullOrWhiteSpace(tableName)) return null;
        if (customTables.TryGetValue(tableName, out var found)) return found;
        var data = NamedTable(archive, "etc/serverparameter.etc", "[recipe custom upgrade table]", tableName);
        return customTables[tableName] = data is { Count: 1057 } ? ParseNamedAdjustment(data) : null;
    }

    private static RecipeAdjustmentTables? ParseNamedAdjustment(IReadOnlyList<PvfToken> data)
    {
        var weights = ImmutableArray.CreateBuilder<int>(32 * 32);
        for (var level = 0; level < 32; level++)
        {
            var start = 1 + level * 33;
            if (data[start].Kind != PvfTokenKind.Int32 || data[start].Value != level) return null;
            var remaining = 1_000_000;
            for (var target = 0; target < 32; target++)
            {
                var value = data[start + 1 + target];
                if (value.Kind != PvfTokenKind.Int32 || value.Value < 0 || value.Value > remaining) return null;
                remaining -= value.Value;
                weights.Add(value.Value);
            }
            if (remaining != 0) return null;
        }
        // These blocks declare a single distribution. Do not reuse it for amplified pieces.
        return new(false, weights.MoveToImmutable(), []);
    }

    private static IReadOnlyList<PvfToken>? NamedTable(PvfArchive archive, string path, string block, string name)
    {
        var sections = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.Sections ?? [];
        var close = "[/" + block[1..];
        IReadOnlyList<PvfToken>? found = null;
        for (var i = 0; i < sections.Count; i++)
        {
            if (sections[i].Name == close) return null;
            if (sections[i].Name != block) continue;
            if (i + 2 >= sections.Count || sections[i].Values.Count != 0 || sections[i + 1].Name != "[table type]"
                || sections[i + 2].Name != close || sections[i + 2].Values.Count != 0
                || sections[i + 1].Values is not [{ IsString: true } type, ..]) return null;
            if (archive.ResolveString(type.Value) == name)
            {
                if (found is not null) return null;
                found = sections[i + 1].Values;
            }
            i += 2;
        }
        return found;
    }

    // Only the event's key can join rows across levels. Adjacent item ids are not reliable.
    internal InfiniteUpgradePreview? PreviewInfiniteUpgrade(int drawingId, int sourceEquipmentId, int reinforcement,
        int rollPerMillion)
    {
        if (reinforcement is < 0 or >= 32 || rollPerMillion is < 0 or >= 1_000_000) return null;
        lock (gate)
        {
            var archive = provider.Archive;
            PathsIndex(archive);
            if (!paths.TryGetValue(drawingId, out var relative) || equipment?.ContainsKey(drawingId) == true) return null;
            if (!infiniteSteps.TryGetValue(drawingId, out var step))
                infiniteSteps[drawingId] = step = ReadInfiniteStep(archive, drawingId, "stackable/" + relative);
            if (step is null || !step.Sources.TryGetValue(sourceEquipmentId, out var key)) return null;
            var remaining = rollPerMillion;
            for (var target = 0; target < 32; target++)
            {
                remaining -= step.Weights[reinforcement * 32 + target];
                if (remaining < 0)
                    return new(drawingId, sourceEquipmentId, step.Targets[key], step.Level, step.NextLevel,
                        key, step.Table, reinforcement, target, rollPerMillion);
            }
            return null;
        }
    }

    private sealed record InfiniteUpgradeStep(int Level, int NextLevel, string Table,
        Dictionary<int, int> Sources, Dictionary<int, int> Targets, ImmutableArray<int> Weights);

    private InfiniteUpgradeStep? ReadInfiniteStep(PvfArchive archive, int drawingId, string path)
    {
        var drawing = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.AtRoot().Sections;
        if (drawing is null) return null;
        IReadOnlyList<PvfToken>? Field(string name) =>
            drawing.Where(s => s.Name == name).ToArray() is [var field] ? field.Values : null;
        string? Text(string name) => Field(name) is [{ IsString: true } t] ? archive.ResolveString(t.Value) : null;
        if (Field("[stackable type]") is not [{ IsString: true } kind, { Kind: PvfTokenKind.Int32, Value: 0 }]
            || archive.ResolveString(kind.Value) != "[recipe]" || Text("[action type]") != "[infinite upgrade recipe]"
            || Text("[item category]") != "event" || Text("[maintain ability]") != "infinite upgrade event"
            || Text("[custom upgrade type]") is not { } table
            || drawing.Any(s => s.Name is "[input item]" or "[output item]" or "[int data]" or "[success rate]"))
            return null;

        var config = PvfDocument.TryOpen(archive, "event/infiniteupgradeevent.evt", PvfPreamble.Ignore)?.AtRoot().Sections;
        if (config is null || config.Where(s => s.Name == "[upgrade recipe]").ToArray() is not [{ Values: var pairs }]
            || pairs.Count < 4 || pairs.Count % 2 != 0 || pairs.Any(t => t.Kind != PvfTokenKind.Int32)) return null;
        var levels = new Dictionary<int, int>();
        var drawings = new HashSet<int>();
        foreach (var pair in pairs.Chunk(2))
            if (pair[0].Value <= 0 || pair[1].Value < 0 || !levels.TryAdd(pair[0].Value, pair[1].Value)
                || !drawings.Add(pair[1].Value)) return null;
        var level = levels.FirstOrDefault(p => p.Value == drawingId).Key;
        var next = levels.Keys.Where(x => x > level).DefaultIfEmpty().Min();
        if (level == 0 || next == 0 || levels[levels.Keys.Max()] != 0 || table != $"infinite_upgrade_event_{level}_level")
            return null;

        // The equal-named reinforcement table has a different grammar. Verify the association
        // but sample exclusively from the millionth-resolution recipe matrix.
        if (NamedTable(archive, "etc/upgrade.etc", "[table]", table) is not { Count: > 1 } ordinary
            || (ordinary.Count - 1) % 19 != 0
            || ordinary.Skip(1).Any(t => t.Kind != PvfTokenKind.Int32 && (t.Kind != PvfTokenKind.Single || !float.IsFinite(t.AsSingle())))
            || ReadNamedAdjustment(archive, table) is not { } weights) return null;

        if (archive.FindFile("equipment/equipment.lst") < 0) return null;
        equipment ??= PvfListFile.Paths(archive, "equipment/equipment.lst", prefix: "equipment/");
        var source = EquipmentAt(level);
        var target = EquipmentAt(next);
        if (source is null || target is null || !source.Keys.ToHashSet().SetEquals(target.Keys)) return null;
        return new(level, next, table, source.ToDictionary(x => x.Value, x => x.Key), target, weights.Reinforcement);

        Dictionary<int, int>? EquipmentAt(int tier)
        {
            if (config.Where(s => s.Name == "[level]" && s.Values.Count > 0 && s.Values[0].Value == tier).ToArray()
                is not [{ Values: var row }] || row.Count < 3 || row.Count % 2 != 1
                || row.Any(t => t.Kind != PvfTokenKind.Int32 || t.Value <= 0)) return null;
            var mapping = new Dictionary<int, int>();
            var seen = new HashSet<int>();
            foreach (var pair in row.Skip(1).Chunk(2))
            {
                var item = pair[1].Value;
                if (!mapping.TryAdd(pair[0].Value, item) || !seen.Add(item) || paths?.ContainsKey(item) == true
                    || !equipment.TryGetValue(item, out var script)
                    || PvfDocument.TryOpen(archive, script, PvfPreamble.Ignore)?.AtRoot().Sections
                        .Where(s => s.Name == "[minimum level]").ToArray() is not
                        [{ Values: [{ Kind: PvfTokenKind.Int32 } rank] }] || rank.Value != tier) return null;
            }
            return mapping;
        }
    }
}
