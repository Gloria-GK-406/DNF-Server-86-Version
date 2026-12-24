using System.Collections.Frozen;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>
/// Reads <c>[equipment effect]</c> stackables and validates non-zero effect IDs against
/// <c>etc/equipmenteffect/equipmenteffect.lst</c>. Effect ID <c>0</c> removes an existing effect.
/// </summary>
internal sealed class PvfEquipmentEffectRuneDefinitionSource(PvfArchiveProvider provider)
    : IEquipmentEffectRuneDefinitionSource, IContentWarmup
{
    private const string StackableListPath = "stackable/stackable.lst";
    private const string EffectListPath = "etc/equipmenteffect/equipmenteffect.lst";
    private const string EquipmentEffectType = "[equipment effect]";

    private static readonly PvfField<IReadOnlyList<PvfToken>> StackableTypeField =
        PvfField.Tokens("[stackable type]", optional: true);
    private static readonly PvfField<IReadOnlyList<int>> IntDataField =
        PvfField.Int32List("[int data]", optional: true);

    private readonly Lock gate = new();
    private readonly Dictionary<int, EquipmentEffectRuneDefinition?> cache = [];
    private IReadOnlyDictionary<int, string>? stackables;
    private FrozenSet<ushort>? validEffectIds;

    public string Name => "equipment-effect-rune";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            EnsureIndex();
            return ValueTask.FromResult(validEffectIds!.Count);
        }
    }

    public ValueTask<EquipmentEffectRuneDefinition?> FindAsync(int runeItemId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (runeItemId <= 0) return ValueTask.FromResult<EquipmentEffectRuneDefinition?>(null);
        lock (gate)
        {
            EnsureIndex();
            if (cache.TryGetValue(runeItemId, out var cached)) return ValueTask.FromResult(cached);
            if (!stackables!.TryGetValue(runeItemId, out var path))
                return ValueTask.FromResult<EquipmentEffectRuneDefinition?>(null);
            EquipmentEffectRuneDefinition? definition;
            try { definition = Read(runeItemId, path); }
            catch (Exception error) when (error is InvalidDataException or ArgumentException) { definition = null; }
            cache[runeItemId] = definition;
            return ValueTask.FromResult(definition);
        }
    }

    private EquipmentEffectRuneDefinition? Read(int runeItemId, string path)
    {
        var archive = provider.Archive;
        var document = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore);
        if (document is null || !document.TryRead(StackableTypeField, out var typeTokens)
            || typeTokens.Count == 0 || !typeTokens[0].IsString)
            return null;
        var typeName = archive.ResolveString(typeTokens[0].Value).Trim();
        if (!string.Equals(typeName, EquipmentEffectType, StringComparison.OrdinalIgnoreCase))
            return null;
        if (!document.TryRead(IntDataField, out var intData) || intData.Count != 1)
            return null;
        var raw = intData[0];
        if (raw == 0) return new(runeItemId, 0);
        if (raw < 0 || raw > ushort.MaxValue) return null;
        var effectId = (ushort)raw;
        return validEffectIds!.Contains(effectId) ? new(runeItemId, effectId) : null;
    }

    private void EnsureIndex()
    {
        if (stackables is not null && validEffectIds is not null) return;
        var archive = provider.Archive;
        stackables = PvfListFile.Paths(archive, StackableListPath, PvfListDuplicates.First, "stackable/");
        var effects = PvfListFile.Paths(archive, EffectListPath, PvfListDuplicates.First, "etc/equipmenteffect/");
        validEffectIds = effects.Keys
            .Where(id => id is > 0 and <= ushort.MaxValue)
            .Select(id => (ushort)id)
            .ToFrozenSet();
    }
}
