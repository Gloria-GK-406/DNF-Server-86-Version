using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfEquipmentResealContentSource(PvfArchiveProvider provider) : IEquipmentResealContentSource, Dfo.Server.Abstractions.Content.IContentWarmup
{
    private readonly Lock gate = new();
    private readonly Dictionary<int, EquipmentResealTable?> materials = [];
    private IReadOnlyDictionary<int, string>? paths;
    private EquipmentResealTable? costs;
    public string Name => "equipment-reseal";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            Index();
            return ValueTask.FromResult(1);
        }
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(paths), nameof(costs))]
    private void Index()
    {
        paths ??= PvfListFile.Paths(provider.Archive, "stackable/stackable.lst", prefix: "stackable/");
        if (costs is not null) return;
        var document = PvfDocument.Open(provider.Archive, "etc/reseal.etc").AtRoot();
        var bands = document.Read(PvfField.Int32List("[grade]"));
        var rarity = document.Read(PvfField.Int32List("[rarity weight]"));
        var repeat = document.Read(PvfField.Int32List("[extended rarity weight]"));
        if (bands.Count == 0 || bands.Any(x => x <= 0) || rarity.Count != 7 || repeat.Count != 7
            || rarity.Any(x => x <= 0) || repeat.Any(x => x < 0))
            throw new InvalidDataException("PVF etc/reseal.etc: invalid reseal costs.");
        costs = new(bands.ToArray(), rarity.ToArray(), repeat.ToArray(), []);
    }

    public EquipmentResealTable? Load(int materialItemId)
    {
        lock (gate)
        {
            if (materialItemId != A21StackableActions.ResealWax) return null;
            if (materials.TryGetValue(materialItemId, out var existing)) return existing;
            Index();
            if (!paths.TryGetValue(materialItemId, out var path)) return null;
            var wax = PvfDocument.Open(provider.Archive, path).AtRoot();
            if (PvfStackableExtensions.Read(provider.Archive, path, wax.Sections) is not null
                || !PvfStackableExtensions.PlainConsumable(provider.Archive, wax.Sections, "[etc]"))
                return materials[materialItemId] = null;
            var allowed = wax.Read(PvfField.Int32List("[Rarity possible explain]"));
            if (allowed.Count != 7 || allowed.Any(x => x is < 0 or > 1) || !allowed.Contains(1))
                throw new InvalidDataException($"PVF {path}: invalid reseal rarity restrictions.");
            return materials[materialItemId] = costs with
            {
                AllowedRarities = allowed.Select((value, index) => (value, index))
                    .Where(x => x.value == 1).Select(x => x.index).ToArray(),
            };
        }
    }
}
