using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Events;

public sealed class SnorkelingRuleService(INpcShopDefinitionSource shops, IDungeonDefinitionSource dungeons,
    ITownDefinitionSource towns, ISnorkelingContentSource content)
{
    internal static readonly TimeSpan RewardMailLifetime = TimeSpan.FromDays(15);

    internal async ValueTask<ManagedEventAvailability> CheckContentAsync(int phase, CancellationToken ct)
    {
        try
        {
            if (!await HasNativeSharkAsync(SnorkelingContent.SharkRegularMapPath, ct).ConfigureAwait(false)
                || !await HasNativeSharkAsync(SnorkelingContent.SharkAlternateMapPath, ct).ConfigureAwait(false))
                return new("浮潜需要在两套赛丽亚房间地图均保留萌萌鲨静态点位的期次 PVF。");

            if (content.Load() is not { } bindings || !bindings.Phases.TryGetValue(phase, out var selected))
                return new($"浮潜第 {phase} 期需要唯一的潜水券和设备升级券声明。");
            var shop = await shops.GetShopAsync(SnorkelingContent.NpcId, ct).ConfigureAwait(false);
            var upgrade = await shops.GetItemAsync(bindings.Upgrade, ct).ConfigureAwait(false);
            var ticket = await shops.GetItemAsync(selected.ChanceTicket, ct).ConfigureAwait(false);
            var offer = await shops.GetItemAsync(selected.MainOffer, ct).ConfigureAwait(false);
            // The selected shelf, both ticket prices and the native dive table must agree on
            // one currency. These are shop prices only. Right-clicking spends just the ticket.
            if (shop?.ShopId == SnorkelingContent.ShopId
                && shop.Pages.Any(page => page.ItemIds.Contains(selected.MainOffer))
                && shop.Pages.Any(page => page.ItemIds.Contains(selected.ChanceTicket))
                && shop.Pages.Any(page => page.ItemIds.Contains(bindings.Upgrade))
                && offer is { IsReadable: true, Materials: [{ ItemId: var coral, Count: > 0, AlternativeItemId: null }] }
                && coral == bindings.Outfitted.Rewards[0].ItemId
                && upgrade is { IsReadable: true, GoldPrice: null,
                    Limit: { Scope: NpcShopLimitScope.Account, Count: > 0, ResetsDaily: false },
                    Materials: [{ ItemId: var upgradeCoral, Count: > 0, AlternativeItemId: null }] }
                && upgradeCoral == coral
                && ticket is { IsReadable: true, GoldPrice: null,
                    Limit: { Scope: NpcShopLimitScope.Account, Count: 1, ResetsDaily: true },
                    Materials: [{ ItemId: var ticketCoral, Count: > 0, AlternativeItemId: null }] }
                && ticketCoral == coral)
                return new(null);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new($"无法读取浮潜 PVF 配置：{error.Message}");
        }
        return new($"浮潜第 {phase} 期需要匹配的萌萌鲨货架和珊瑚兑换配置。");
    }

    private async ValueTask<bool> HasNativeSharkAsync(string map, CancellationToken ct) =>
        (await towns.GetMapGeometryAsync(map, ct).ConfigureAwait(false))?.NpcPositions
            ?.Count(npc => npc.NpcId == SnorkelingContent.NpcId) == 1;

    internal async ValueTask<bool> RecommendedAsync(int dungeonId, int level, CancellationToken ct) =>
        await dungeons.GetAsync(dungeonId, ct).ConfigureAwait(false) is { } dungeon
        && DungeonRecommendation.IsRecommended(dungeon, level);

    internal static bool IsShopNpc(int npcId) => npcId == SnorkelingContent.NpcId;

    internal static bool IsShopArea(byte townId, byte areaId) => (townId, areaId) switch
    {
        (1 or 2 or 3 or 4 or 5 or 17 or 19 or 20 or 21 or 22, 0) => true,
        (18 or 28, 1) => true,
        (9, 2) or (11 or 14, 3) or (6, 4) => true,
        _ => false,
    };

    internal NpcShopPurchaseKey ScopePurchaseCounter(NpcShopPurchaseKey key, string season, int phase)
    {
        // The upgrade tiers span the season, and all chance-ticket templates share the daily limit.
        var bindings = content.Load();
        var chanceTicket = bindings?.Phases.Values.Any(p => p.ChanceTicket == key.ItemId) == true;
        var scope = chanceTicket || key.ItemId == bindings?.Upgrade ? 0 : phase;
        return key with
        {
            ItemId = chanceTicket ? bindings!.Phases.MinBy(pair => pair.Key).Value.ChanceTicket : key.ItemId,
            Period = $"{season}:{scope}:{key.Period}",
        };
    }

    internal static SnorkelingProgress ForDay(SnorkelingProgress current, long gameDay) =>
        current.GameDay == gameDay ? current
            : current with { GameDay = gameDay, DivesToday = 0, RecommendedClears = 0, TicketUsed = false };

    internal static SnorkelingState Snapshot(SnorkelingProgress current) =>
        new(current.TotalDives, RemainingDives(current), current.RecommendedClears, current.DivesToday, current.EquipmentLevel);

    private static int RemainingDives(SnorkelingProgress current) =>
        Math.Clamp(2 + current.RecommendedClears / 2 + (current.TicketUsed ? 1 : 0) - current.DivesToday,
            0, SnorkelingContent.MaxDives);

    internal static SnorkelingProgress? AdvanceDive(SnorkelingProgress current) =>
        RemainingDives(current) == 0 ? null
            : current with { DivesToday = current.DivesToday + 1, TotalDives = checked(current.TotalDives + 1) };

    internal static SnorkelingProgress? AdvanceRecommendedClear(SnorkelingProgress current) =>
        current.RecommendedClears == SnorkelingContent.MaxDives ? null
            : current with { RecommendedClears = current.RecommendedClears + 1 };

    internal (SnorkelingProgress Next, int Count) UseTicket(int phase, bool upgrade, int itemId, SnorkelingProgress current)
    {
        if (content.Load() is not { } bindings || !bindings.Phases.TryGetValue(phase, out var selected)
            || itemId != (upgrade ? bindings.Upgrade : selected.ChanceTicket))
            throw new OpeningRejectedException(OpeningRejection.WrongItem, "Wrong snorkeling ticket for this action or phase.");
        if (upgrade ? current.EquipmentLevel >= SnorkelingContent.MaxEquipmentLevel : current.TicketUsed)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Snorkeling ticket limit reached.");
        return (upgrade ? current with { EquipmentLevel = current.EquipmentLevel + 1 }
            : current with { TicketUsed = true }, 1);
    }

    internal (SnorkelingCatch Catch, IReadOnlyList<ItemDeliveryGrant> Grants)? DrawReward(
        int level, int totalDives, int roll) => content.Load() is { } definition
            ? DrawReward(definition.Outfitted, level, totalDives, roll) : null;

    internal static (SnorkelingCatch Catch, IReadOnlyList<ItemDeliveryGrant> Grants) DrawReward(
        SnorkelingRewardGroup group, int level, int totalDives, int roll)
    {
        if (level is < 0 or > SnorkelingContent.MaxEquipmentLevel) throw new ArgumentOutOfRangeException(nameof(level));
        if (roll is < 0 or >= SnorkelingContent.DrawRange) throw new ArgumentOutOfRangeException(nameof(roll));
        // Level zero has no fish probability. Higher levels have a complete distribution.
        var choice = 0;
        if (level > 0)
        {
            foreach (var weight in group.FishWeightsByLevel[level])
            {
                choice++;
                if (roll < weight) break;
                roll -= weight;
            }
        }
        var selected = group.Rewards[choice];
        var reward = new ItemDeliveryGrant(selected.ItemId, selected.Count);
        return ((SnorkelingCatch)choice, totalDives == SnorkelingContent.Milestone
            ? [reward, new(SnorkelingContent.MilestoneItem, 1)] : [reward]);
    }
}
