using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfInventoryExpansionDefinitionSource(PvfArchiveProvider provider) : IInventoryExpansionDefinitionSource, Dfo.Server.Abstractions.Content.IContentWarmup
{
    private static readonly PvfField<int> RequiredLevel = PvfField.Int32("[required level]");
    private static readonly PvfField<IReadOnlyList<int>> UpgradeInfo = PvfField.Int32List("[upgrade info]");
    private readonly Lock gate = new();
    private AccountCargoDefinition? account;
    private IReadOnlyDictionary<int, string>? paths;
    private readonly Dictionary<int, PvfStackableShopServices.Binding> items = [];
    public string Name => "inventory-expansion";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            Load();
            return ValueTask.FromResult(paths!.Count);
        }
    }

    public ValueTask<AccountCargoDefinition> AccountCargoAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate) { Load(); return ValueTask.FromResult(account!); }
    }
    public ValueTask<InventoryExpansionGrant?> ItemAsync(int itemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate) { Load(); return ValueTask.FromResult(Item(itemId).Expansion); }
    }
    public ValueTask<InventoryExpansionGrant?> ProductAsync(int productId, int itemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            Load();
            var tier = account!.Tiers.SingleOrDefault(t => t.ProductId > 0 && t.ProductId == productId);
            var item = Item(itemId);
            if (tier is null) return ValueTask.FromResult(item.DirectPurchase);
            // A product cannot be both an account tier and a second, item-defined service.
            return ValueTask.FromResult(item.IsService ? null
                : new InventoryExpansionGrant(InventoryExpansionKind.AccountCargo, tier.Capacity, productId));
        }
    }
    private void Load()
    {
        if (account is not null) return;
        var archive = provider.Archive;
        var document = PvfDocument.Open(archive, "etc/accountcargo.etc");
        if (!document.TryRead(RequiredLevel, out var level) || level < 1
            || !document.TryRead(UpgradeInfo, out var values) || values.Count == 0 || values.Count % 6 != 0)
            throw new InvalidDataException("Invalid account cargo declaration.");
        var tiers = new List<AccountCargoTier>();
        for (var i = 0; i < values.Count; i += 6)
        {
            var tier = new AccountCargoTier(values[i], values[i+1], values[i+2], values[i+3], values[i+4], values[i+5]);
            if (tier.Capacity <= (tiers.LastOrDefault()?.Capacity ?? 0) || tier.Capacity > 120 || tier.GoldLimit <= 0
                || tier.MaterialCount < 0 || tier.GoldCost < 0 || tier.MaterialCount > 0 && tier.MaterialId <= 0
                || tier.GoldCost == 0 && tier.MaterialCount == 0 && tier.ProductId <= 0)
                throw new InvalidDataException("Unsupported account cargo tier.");
            tiers.Add(tier);
        }
        paths = PvfListFile.Paths(archive, "stackable/stackable.lst", prefix: "stackable/");
        account = new(level, tiers);
    }

    private PvfStackableShopServices.Binding Item(int itemId)
    {
        if (!paths!.TryGetValue(itemId, out var path)) return default;
        if (items.TryGetValue(itemId, out var cached)) return cached;
        var archive = provider.Archive;
        var root = PvfDocument.Open(archive, path).AtRoot().Sections;
        return items[itemId] = PvfStackableShopServices.Decode(archive, itemId, root, PvfStackableExtensions.Read(archive, path, root));
    }
}
