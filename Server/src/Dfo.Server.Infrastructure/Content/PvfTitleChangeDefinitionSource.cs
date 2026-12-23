using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>Reads <c>etc/aradtitlechange_main.etc</c> and <c>etc/aradtitlechange_sub.etc</c> for <c>CMD 0x03B0</c>.</summary>
internal sealed class PvfTitleChangeDefinitionSource(PvfArchiveProvider provider)
    : ITitleChangeDefinitionSource, IContentWarmup
{
    private const string MainTablePath = "etc/aradtitlechange_main.etc";
    private const string SubTablePath = "etc/aradtitlechange_sub.etc";
    private const string StackableListPath = "stackable/stackable.lst";
    private const int ProbabilityScale = 10_000;

    private static readonly BusinessSlot TitleWornSlot = new(BusinessInventorySpace.WornEquipment, 1);

    private static readonly PvfField<string> EquipmentTypeField = PvfField.Custom<string>("[equipment type]",
        (archive, values, source) =>
        {
            if (values.Count is < 1 or > 2 || !values[0].IsString
                || (values.Count == 2 && (values[1].Kind != PvfTokenKind.Int32 || values[1].Value < 0)))
                throw new InvalidDataException($"PVF '{source}', field '[equipment type]': invalid declaration.");
            return archive.ResolveString(values[0].Value);
        }, optional: true);

    private readonly Lock gate = new();
    private Dictionary<int, TitleChangeDefinition>? definitions;

    public string Name => "title-change";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var table = EnsureLoaded();
            return ValueTask.FromResult(table.Count);
        }
    }

    public ValueTask<TitleChangeDefinition?> FindAsync(int sourceItemId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var table = EnsureLoaded();
            return ValueTask.FromResult(table.TryGetValue(sourceItemId, out var definition) ? definition : null);
        }
    }

    private Dictionary<int, TitleChangeDefinition> EnsureLoaded()
    {
        if (definitions is not null) return definitions;
        var archive = provider.Archive;
        var mainIndex = archive.FindFile(MainTablePath);
        var subIndex = archive.FindFile(SubTablePath);
        if (mainIndex < 0 || subIndex < 0)
        {
            definitions = [];
            return definitions;
        }

        var stackables = PvfListFile.Paths(archive, StackableListPath, PvfListDuplicates.First, "stackable/");
        var equipment = PvfEntryLifecycleContentSource.ReadEquipmentPaths(archive);
        var titleCache = new Dictionary<int, bool>();
        var outcomes = ReadSubTable(archive, subIndex);
        var mainEntries = ReadMainTable(archive, mainIndex);
        var loaded = new Dictionary<int, TitleChangeDefinition>();

        foreach (var entry in mainEntries)
        {
            if (entry.SourceItemId <= 0 || !stackables.ContainsKey(entry.SourceItemId))
                continue;

            var byTarget = new Dictionary<int, TitleChangeTargetDefinition>();
            foreach (var target in entry.Targets)
            {
                if (target.ItemId <= 0 || !IsTitleEquipment(archive, equipment, titleCache, target.ItemId))
                    continue;
                if (!outcomes.TryGetValue(target.ItemId, out var outcome))
                    continue;

                var effectiveRate = Math.Clamp(target.SuccessRate > 0 ? target.SuccessRate : entry.SuccessRate,
                    0, ProbabilityScale);
                var success = NormalizeResults(archive, equipment, titleCache, outcome.Success);
                var failure = NormalizeResults(archive, equipment, titleCache, outcome.Failure);

                var valid = effectiveRate switch
                {
                    >= ProbabilityScale => success.Count > 0,
                    <= 0 => failure.Count > 0,
                    _ => success.Count > 0 && failure.Count > 0,
                };
                if (!valid) continue;

                byTarget[target.ItemId] = new(target.ItemId, effectiveRate, success, failure);
            }

            if (byTarget.Count > 0)
                loaded[entry.SourceItemId] = new(entry.SourceItemId, byTarget.Values.ToArray());
        }

        definitions = loaded;
        return definitions;
    }

    private static bool IsTitleEquipment(PvfArchive archive, IReadOnlyDictionary<int, string> equipment,
        Dictionary<int, bool> cache, int itemId)
    {
        if (cache.TryGetValue(itemId, out var cached)) return cached;
        var isTitle = false;
        if (equipment.TryGetValue(itemId, out var relativePath))
        {
            try
            {
                var doc = PvfDocument.TryOpen(archive, "equipment/" + relativePath, PvfPreamble.Ignore);
                if (doc is not null && doc.TryRead(EquipmentTypeField, out var typeName)
                    && PvfEquipmentSlots.BusinessByName.TryGetValue(typeName, out var slot))
                    isTitle = slot == TitleWornSlot;
            }
            catch (InvalidDataException)
            {
                isTitle = false;
            }
        }
        cache[itemId] = isTitle;
        return isTitle;
    }

    private static IReadOnlyList<TitleChangeWeightedResult> NormalizeResults(PvfArchive archive,
        IReadOnlyDictionary<int, string> equipment, Dictionary<int, bool> titleCache,
        IReadOnlyList<TitleChangeWeightedResult> raw)
    {
        var totals = new Dictionary<int, long>();
        var order = new List<int>();
        foreach (var option in raw)
        {
            if (option.ItemId <= 0 || option.Weight <= 0
                || !IsTitleEquipment(archive, equipment, titleCache, option.ItemId))
                continue;
            if (!totals.TryGetValue(option.ItemId, out var current))
                order.Add(option.ItemId);
            totals[option.ItemId] = Math.Min(int.MaxValue, current + option.Weight);
        }
        return order.Select(id => new TitleChangeWeightedResult(id, (int)totals[id])).ToArray();
    }

    private static List<MainEntry> ReadMainTable(PvfArchive archive, int fileIndex)
    {
        var entries = new List<MainEntry>();
        var reader = archive.OpenScript(fileIndex);
        while (reader.Read(out var token))
        {
            if (!IsTag(archive, token, "[title change item id]")) continue;
            if (!reader.Read(out var idToken) || idToken.Kind != PvfTokenKind.Int32) continue;

            var sourceItemId = idToken.Value;
            var successRate = 0;
            var targets = new List<(int ItemId, int SuccessRate)>();
            var valid = sourceItemId > 0;

            while (reader.Read(out var inner))
            {
                if (IsTag(archive, inner, "[/title change item id]")) break;
                if (IsTag(archive, inner, "[success rate]"))
                {
                    if (!reader.Read(out var rateToken) || rateToken.Kind != PvfTokenKind.Int32 || rateToken.Value < 0)
                        valid = false;
                    else
                        successRate = rateToken.Value;
                }
                else if (IsTag(archive, inner, "[resource title item]"))
                {
                    var values = ReadIntBlock(archive, ref reader, "[/resource title item]");
                    if (values is null || values.Count == 0 || values.Count % 2 != 0)
                        valid = false;
                    else
                    {
                        for (var i = 0; i < values.Count; i += 2)
                        {
                            if (values[i] <= 0 || values[i + 1] < 0)
                            {
                                valid = false;
                                break;
                            }
                            targets.Add((values[i], values[i + 1]));
                        }
                    }
                }
                else if (IsTag(archive, inner, "[final title item id]"))
                {
                    SkipUntilTag(archive, ref reader, "[/final title item id]");
                }
            }

            if (valid && targets.Count > 0)
                entries.Add(new(sourceItemId, successRate, targets));
        }
        return entries;
    }

    private static Dictionary<int, SubEntry> ReadSubTable(PvfArchive archive, int fileIndex)
    {
        var entries = new Dictionary<int, SubEntry>();
        var reader = archive.OpenScript(fileIndex);
        while (reader.Read(out var token))
        {
            if (!IsTag(archive, token, "[resource title item id]")) continue;
            if (!reader.Read(out var idToken) || idToken.Kind != PvfTokenKind.Int32) continue;

            var targetItemId = idToken.Value;
            var success = new List<TitleChangeWeightedResult>();
            var failure = new List<TitleChangeWeightedResult>();
            var valid = targetItemId > 0;

            while (reader.Read(out var inner))
            {
                if (IsTag(archive, inner, "[/resource title item id]")) break;
                if (IsTag(archive, inner, "[success title item]"))
                {
                    if (!ReadWeightedBlock(archive, ref reader, "[/success title item]", success))
                        valid = false;
                }
                else if (IsTag(archive, inner, "[fail title item]"))
                {
                    if (!ReadWeightedBlock(archive, ref reader, "[/fail title item]", failure))
                        valid = false;
                }
            }

            if (valid)
                entries[targetItemId] = new(success, failure);
        }
        return entries;
    }

    private static bool ReadWeightedBlock(PvfArchive archive, ref PvfTokenReader reader, string endTag,
        List<TitleChangeWeightedResult> results)
    {
        var values = ReadIntBlock(archive, ref reader, endTag);
        if (values is null || values.Count % 2 != 0) return false;
        for (var i = 0; i < values.Count; i += 2)
        {
            if (values[i] <= 0 || values[i + 1] <= 0) return false;
            results.Add(new(values[i], values[i + 1]));
        }
        return true;
    }

    private static List<int>? ReadIntBlock(PvfArchive archive, ref PvfTokenReader reader, string endTag)
    {
        var values = new List<int>();
        var valid = true;
        while (reader.Read(out var token))
        {
            if (IsTag(archive, token, endTag)) return valid ? values : null;
            if (token.Kind != PvfTokenKind.Int32) valid = false;
            else values.Add(token.Value);
        }
        return null;
    }

    private static void SkipUntilTag(PvfArchive archive, ref PvfTokenReader reader, string endTag)
    {
        while (reader.Read(out var token))
            if (IsTag(archive, token, endTag)) return;
    }

    private static bool IsTag(PvfArchive archive, PvfToken token, string expected) =>
        token.Kind == PvfTokenKind.Identifier
        && string.Equals(archive.ResolveString(token.Value), expected, StringComparison.OrdinalIgnoreCase);

    private sealed record MainEntry(int SourceItemId, int SuccessRate, List<(int ItemId, int SuccessRate)> Targets);

    private sealed record SubEntry(List<TitleChangeWeightedResult> Success, List<TitleChangeWeightedResult> Failure);
}
