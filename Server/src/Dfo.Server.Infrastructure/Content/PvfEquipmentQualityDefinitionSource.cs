using System.Collections.Frozen;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfEquipmentQualityDefinitionSource(PvfArchiveProvider provider) : IEquipmentQualityDefinitionSource, Dfo.Server.Abstractions.Content.IContentWarmup
{
    private static readonly PvfField<IReadOnlyList<PvfToken>> Type = PvfField.Tokens("[stackable type]", optional: true);
    private static readonly PvfField<IReadOnlyList<string>> AllowedTypes = PvfField.Strings("[usable equip type]", optional: true);
    private readonly Lock gate = new();
    private readonly Dictionary<int, EquipmentQualityMaterialDefinition?> cache = [];
    private IReadOnlyDictionary<int, string>? paths;
    public string Name => "equipment-quality-index";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var archive = provider.Archive;
            PathsIndex(archive);
            return ValueTask.FromResult(paths.Count);
        }
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(paths))]
    private void PathsIndex(Dfo.Pvf.PvfArchive archive)
    {
        paths ??= PvfListFile.Paths(archive, "stackable/stackable.lst", prefix: "stackable/");
    }

    public ValueTask<EquipmentQualityMaterialDefinition?> FindAsync(int itemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (cache.TryGetValue(itemId, out var existing)) return ValueTask.FromResult(existing);
            var archive = provider.Archive;
            PathsIndex(archive);
            var found = paths.TryGetValue(itemId, out var path) ? Read(archive, itemId, path) : null;
            cache[itemId] = found;
            return ValueTask.FromResult(found);
        }
    }

    private static EquipmentQualityMaterialDefinition? Read(PvfArchive archive, int itemId, string path)
    {
        var document = PvfDocument.Open(archive, path).AtRoot();
        // Some shipped list entries point to empty scripts. They are not quality materials.
        if (!document.TryRead(Type, PvfItemFieldRepeats.For(Type), out var values)
            || values is not [{ IsString: true } name, { Kind: PvfTokenKind.Int32, Value: 0 }]
            || document.Sections.Count(s => s.Name == Type.Name) != 1) return null;
        var type = archive.ResolveString(name.Value).Trim().Trim('[', ']');
        var declaration = PvfStackableExtensions.Read(archive, path, document.Sections);
        if (type is "kaleido" or "kaleido box" or "gold kaleido" or "gold kaleido box")
        {
            if (declaration is not null) return null;
            var actions = document.Sections.Where(s => s.Name == "[action type]").ToArray();
            if (actions.Length != 0 && (actions is not [{ Values:
                [{ IsString: true } action, { Kind: PvfTokenKind.Int32, Value: 0 }] }]
                || archive.ResolveString(action.Value) != "[kaleido]")) return null;
        }
        else if (declaration is not null || !A21StackableActions.IsQualityBox(itemId)
            || !PvfStackableExtensions.PlainConsumable(archive, document.Sections, "[etc]")) return null;

        var highest = type is "gold kaleido" or "gold kaleido box";
        var restrictions = document.Sections.Where(s => s.Name == AllowedTypes.Name).ToArray();
        if (restrictions.Length == 0) return new(highest, null);
        if (restrictions is not [{ Values: { Count: > 0 } types }] || types.Any(t => !t.IsString)) return null;
        var allowed = document.Read(AllowedTypes).Select(value => value.Trim().Trim('[', ']')).ToFrozenSet(StringComparer.Ordinal);
        return allowed.Contains("") ? null : new(highest, allowed);
    }
}
