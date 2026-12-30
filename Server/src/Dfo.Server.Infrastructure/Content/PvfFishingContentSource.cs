using System.Collections.Immutable;
using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfFishingContentSource(PvfArchiveProvider provider, PvfActivityStackableIndex items,
    IPackageOpeningDefinitionSource packages, INpcShopDefinitionSource shops) : IFishingContentSource
{
    // All callers use the same immutable archive. Cancelling one request must not poison the lazy load.
    private readonly Lazy<Task<FishingDefinition?>> definition = new(() => ReadAsync(provider, items, packages, shops));

    public ValueTask<FishingDefinition?> LoadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return new(definition.Value.WaitAsync(ct));
    }

    private static async Task<FishingDefinition?> ReadAsync(PvfArchiveProvider provider, PvfActivityStackableIndex items,
        IPackageOpeningDefinitionSource packages, INpcShopDefinitionSource shops)
    {
        if (!provider.IsConfigured) return null;
        try
        {
            var table = PvfDocument.TryOpen(provider.Archive, "event/chn_event/chn_fishing2nd.evt");
            if (table is null || !IsSingleSeason(table) || !HasUnambiguousLists(provider)) return null;
            var root = table.AtRoot();
            var bait = root.Read(PvfField.Int32List("[bait]"));
            var seconds = root.Read(PvfField.Int32List("[process time seconds]"));
            var rewards = root.Read(PvfField.Int32List("[reward item]"));
            var special = root.Read(PvfField.Int32("[special fish]"));
            var empty = root.Read(PvfField.Int32("[boost null item]"));
            var music = root.Read(PvfField.Int32("[music box]"));
            if (bait.Count != 8 || seconds.Count != 3 || rewards.Count != 6
                || music != FishingClient.MusicBox || special <= 0 || empty <= 0
                || bait.Any(value => value <= 0) || rewards.Any(value => value <= 0)
                // A21 converts every stage to signed 32-bit milliseconds at RVA 0x002CBE17.
                || seconds.Any(value => value is <= 0 or > int.MaxValue / 1000)
                || !items.IsPassiveMaterial(empty) || !items.IsStackable(music, "[auto use special buff]")) return null;

            var identities = new HashSet<int> { empty, music };
            if (identities.Count != 2 || !bait.All(identities.Add)) return null;
            var shop = await shops.GetShopAsync(FishingClient.MerchantNpcId, CancellationToken.None).ConfigureAwait(false);
            if (shop is not { NpcId: FishingClient.MerchantNpcId, ShopId: FishingClient.MerchantShopId }) return null;
            var shelf = shop.Pages.SelectMany(page => page.ItemIds).ToHashSet();
            var steps = ImmutableArray.CreateBuilder<FishingBaitStep>(3);
            var ordinary = new HashSet<int> { bait[0], bait[2], bait[4] };
            var elapsed = 0;
            for (var i = 0; i < 3; i++)
            {
                var id = rewards[i * 2];
                if (!ordinary.Remove(id) || !shelf.Contains(id)) return null;
                elapsed += seconds[i];
                steps.Add(new(elapsed, id, rewards[i * 2 + 1]));
            }

            var fish = await ReadFishAsync(special, identities, shelf, shops, items).ConfigureAwait(false);
            if (fish is null) return null;
            return await ReadPondAsync(bait, steps.MoveToImmutable(), fish, identities, music, empty, packages, items)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (PvfActivityStackableIndex.Unavailable(error)) { return null; }
    }

    // The archive shares these list views with the shop and package readers. Empty/missing
    // lists and duplicate IDs are reported by the archive as distinct exceptions.
    private static bool HasUnambiguousLists(PvfArchiveProvider provider)
    {
        try
        {
            foreach (var list in new[] { "npc/npc.lst", "itemshop/itemshop.lst", "stackable/stackable.lst", "equipment/equipment.lst" })
                _ = PvfListFile.Paths(provider.Archive, list);
            return true;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
    }

    private static bool IsSingleSeason(PvfDocument table)
    {
        // Match the entire block so nested, repeated and unterminated seasons cannot
        // accidentally reuse a reward table belonging to a different pond.
        foreach (var name in new[] { "bait", "special fish", "boost null item", "music box", "process time seconds", "reward item" })
        {
            var open = $"[{name}]";
            var close = $"[/{name}]";
            var seen = false;
            for (var i = 0; i < table.Sections.Count; i++)
            {
                if (table.Sections[i].Name == close) return false;
                if (table.Sections[i].Name != open) continue;
                if (seen || ++i == table.Sections.Count || table.Sections[i].Name != close
                    || table.Sections[i].Values.Count != 0) return false;
                seen = true;
            }
            if (!seen) return false;
        }
        return true;
    }

    private static async Task<int[]?> ReadFishAsync(int special, HashSet<int> identities, HashSet<int> shelf,
        INpcShopDefinitionSource shops, PvfActivityStackableIndex items)
    {
        // Follow only the three direct exchanges ending in [special fish]. An unrelated
        // item sold for one of these species does not become a catch.
        var fish = new int[4];
        for (var i = fish.Length - 1; i >= 0; i--)
        {
            if (!identities.Add(special) || !items.IsPassiveMaterial(special)) return null;
            fish[i] = special;
            var offer = await shops.GetItemAsync(special, CancellationToken.None).ConfigureAwait(false);
            if (offer is not { IsReadable: true } || offer.ItemId != special) return null;
            if (i == 0)
            {
                if (offer.Materials.Count != 0) return null;
                break;
            }
            if (!shelf.Contains(special) || offer.GoldPrice is > 0
                || offer.Materials is not [{ ItemId: > 0 and var previous, Count: > 0, AlternativeItemId: null }])
                return null;
            special = previous;
        }
        return fish;
    }

    private static async Task<FishingDefinition?> ReadPondAsync(IReadOnlyList<int> bait, ImmutableArray<FishingBaitStep> steps,
        int[] fish, HashSet<int> identities, int music, int empty,
        IPackageOpeningDefinitionSource packages, PvfActivityStackableIndex items)
    {
        var tiers = ImmutableArray.CreateBuilder<FishingTier>(4);
        int can = 0, bag = 0;
        for (var tier = 0; tier < 4; tier++)
        {
            var id = bait[tier * 2];
            var poolId = bait[tier * 2 + 1];
            if (!items.IsPassiveMaterial(id) || !items.IsStackable(poolId, "[booster]")) return null;
            var pool = await packages.GetAsync(poolId, CancellationToken.None).ConfigureAwait(false);
            if (pool is not { Kind: OpeningPackageKind.Package, Diagnostics.IsEmpty: true, FixedRewards.IsEmpty: true }
                || pool.ItemId != poolId || pool.Pools.Length != (tier < 2 ? 2 : 3)
                || pool.Pools.Any(p => p is not { Draws: 1, Job: null } || p.Choices.IsEmpty
                    || p.Choices.Any(c => c.Weight <= 0 || c.Reward.Count != 1))) return null;

            // The first and optional third groups each pair a common item with a sentinel.
            if (!Pair(pool.Pools[0], music, ref can)
                || pool.Pools.Length == 3 && !Pair(pool.Pools[2], empty, ref bag)) return null;
            var catches = pool.Pools[1].Choices.Select(c => c.Reward.ItemId).ToHashSet();
            if (catches.Count != pool.Pools[1].Choices.Length || !catches.IsSubsetOf(fish.Append(empty))
                || !catches.Overlaps(fish)) return null;
            tiers.Add(new(id, pool));
        }
        if (!identities.Add(can) || !identities.Add(bag) || !items.IsPassiveMaterial(can)
            || !items.IsStackable(bag, "[booster]") || !fish.ToHashSet().IsSubsetOf(
                tiers.SelectMany(t => t.Pool.Pools[1].Choices).Select(c => c.Reward.ItemId))) return null;
        return new(tiers.MoveToImmutable(), steps, [.. fish], can, bag, empty);
    }

    private static bool Pair(OpeningRewardPool pool, int sentinel, ref int common)
    {
        if (pool.Choices is not [var first, var second]) return false;
        var item = first.Reward.ItemId == sentinel ? second.Reward.ItemId
            : second.Reward.ItemId == sentinel ? first.Reward.ItemId : 0;
        if (item <= 0 || item == sentinel || common != 0 && common != item) return false;
        common = item;
        return true;
    }
}
