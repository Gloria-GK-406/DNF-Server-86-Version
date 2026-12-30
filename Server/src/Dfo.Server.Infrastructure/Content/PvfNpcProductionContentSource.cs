using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>Roger's production menu lists service recipes, not items to be purchased.</summary>
internal sealed class PvfNpcProductionContentSource(PvfArchiveProvider provider, INpcShopDefinitionSource shops)
    : INpcProductionContentSource, IContentWarmup
{
    private const int Roger = 29;
    private const int Menu = 20;
    private readonly Lazy<IReadOnlyDictionary<int, string>> stackables =
        new(() => PvfListFile.Paths(provider.Archive, "stackable/stackable.lst", prefix: "stackable/"));
    private readonly Lazy<bool> declared = new(() => HasProductionRole(provider.Archive));

    public string Name => "npc-production-index";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var indexed = stackables.Value.Count;
        return ValueTask.FromResult(declared.Value ? indexed : 0);
    }

    // A service drawing must not gain a second, carried-item entry just because its price is readable.
    internal static HashSet<int> ReservedDrawings(PvfArchiveProvider provider)
    {
        var archive = provider.Archive;
        // Some minimal archives omit these optional lists or supply an empty script.
        // A non-empty malformed list still goes through the normal parser.
        var npcs = archive.FindFile("npc/npc.lst");
        var shops = archive.FindFile("itemshop/itemshop.lst");
        if (npcs < 0 || shops < 0 || archive.GetEntry(npcs).DataSize == 0 || archive.GetEntry(shops).DataSize == 0)
            return [];
        var menu = new PvfNpcShopDefinitionSource(provider).GetShopVariant(Roger, Menu);
        return menu?.Pages.SelectMany(page => page.ItemIds).ToHashSet() ?? [];
    }

    private static bool HasProductionRole(PvfArchive archive)
    {
        var path = PvfListFile.Paths(archive, "npc/npc.lst").GetValueOrDefault(Roger);
        var roles = path is null ? null : PvfDocument.TryOpen(archive, "npc/" + path, PvfPreamble.Ignore)?
            .AtRoot().Sections.Where(s => s.Name == "[role]").ToArray();
        if (roles is not [var role] || role.Values.Count % 2 != 0) return false;
        var menus = role.Values.Chunk(2).Where(pair => pair[0].IsString &&
            archive.ResolveString(pair[0].Value) == "[product item]").Select(pair => pair[1]).ToArray();
        return menus is [{ Kind: PvfTokenKind.Int32, Value: Menu }];
    }

    public async ValueTask<NpcProductionDefinition?> FindAsync(int recipeId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!declared.Value || await shops.GetShopVariantAsync(Roger, Menu, ct).ConfigureAwait(false)
            is not { NpcId: Roger, ShopId: Menu, VisibleOnDungeonClear: false } menu
            || menu.Pages.Count(page => page.Job is null && page.ExpertJob is null
                && page.MinimumExpertJobLevel == 0 && page.ItemIds.Contains(recipeId)) != 1) return null;

        var archive = provider.Archive;
        IReadOnlyList<PvfSection> Read(int id) => stackables.Value.TryGetValue(id, out var path)
            ? PvfDocument.TryOpen(archive, path)?.AtRoot().Sections ?? [] : [];
        bool Material(int id) => Read(id).Where(s => s.Name == "[stackable type]").ToArray() is
            [{ Values: [{ IsString: true } type, { Kind: PvfTokenKind.Int32 }] }]
            && archive.ResolveString(type.Value) == "[material]";

        var fields = Read(recipeId);
        if (fields.Any(s => s.Name is not ("[name]" or "[grade]" or "[attach type]" or "[rarity]" or "[weight]"
                or "[usable job]" or "[minimum level]" or "[icon]" or "[icon mark]" or "[stackable type]"
                or "[input item]" or "[output item]" or "[need skill]" or "[string data]"))
            || fields.DistinctBy(s => s.Name).Count() != fields.Count) return null;
        IReadOnlyList<PvfToken>? Field(string name) => fields.FirstOrDefault(s => s.Name == name)?.Values;
        if (Field("[stackable type]") is not [{ IsString: true } kind, { Kind: PvfTokenKind.Int32, Value: 0 }]
            || archive.ResolveString(kind.Value) != "[recipe]"
            || Field("[usable job]") is not [{ IsString: true } job] || archive.ResolveString(job.Value) != "[all]"
            || Field("[minimum level]") is not [{ Kind: PvfTokenKind.Int32, Value: 1 }]
            || Field("[need skill]") is not []
            || Field("[string data]") is not [{ IsString: true } group]
            || archive.ResolveString(group.Value) is not ("[craftmanship]" or "[weaving]")
            || Field("[input item]") is not [{ Kind: PvfTokenKind.Int32, Value: > 0 and var material },
                { Kind: PvfTokenKind.Int32, Value: > 0 and var count }, { Kind: PvfTokenKind.Int32, Value: 0 },
                { Kind: PvfTokenKind.Int32, Value: > 0 and var gold }]
            || Field("[output item]") is not [{ Kind: PvfTokenKind.Int32, Value: > 0 and var product },
                { Kind: PvfTokenKind.Int32, Value: 1 }]
            || product == material || !Material(material) || !Material(product)) return null;
        return new(Roger, Menu, recipeId, new(material, count), gold, product);
    }
}
