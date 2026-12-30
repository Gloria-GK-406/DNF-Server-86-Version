using System.Collections.Concurrent;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.PrivateStore;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfPrivateStoreDollDefinitionSource(PvfArchiveProvider provider)
    : IPrivateStoreDollDefinitionSource, IContentWarmup
{
    private readonly Lazy<IReadOnlyDictionary<int, string>> stackables = new(() =>
        PvfListFile.Paths(provider.Archive, "stackable/stackable.lst", prefix: "stackable/"));
    private readonly Lazy<IReadOnlyDictionary<int, string>?> equipment = new(() =>
        provider.Archive.FindFile("equipment/equipment.lst") < 0 ? null :
            PvfListFile.Paths(provider.Archive, "equipment/equipment.lst"));
    private readonly ConcurrentDictionary<int, int?> tiers = new();

    public string Name => "private-store-doll-index";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(stackables.Value.Count + (equipment.Value?.Count ?? 0));
    }

    public int? Tier(int itemId)
    {
        if (itemId <= 0 || !provider.IsConfigured || !stackables.Value.ContainsKey(itemId)
            || equipment.Value?.ContainsKey(itemId) == true) return null;
        return tiers.GetOrAdd(itemId, Read);
    }

    private int? Read(int itemId)
    {
        var archive = provider.Archive;
        var path = stackables.Value[itemId];
        var root = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.AtRoot().Sections;
        if (root is null || !PvfStackableExtensions.PlainConsumable(archive, root, "[expert town potion]")
            || PvfStackableExtensions.Read(archive, path, root) is not null
            || root.Where(s => s.Name == "[expert type]").ToArray() is not [{ Values: [{ IsString: true } expert] }]
            || archive.ResolveString(expert.Value) != "[doll_controller]") return null;
        return root.Where(s => s.Name == "[shop doll]").ToArray() is
            [{ Values: [{ Kind: PvfTokenKind.Int32, Value: var tier }] }] ? tier : null;
    }
}
