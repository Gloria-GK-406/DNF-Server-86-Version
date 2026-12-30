using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Events;

internal sealed class FishingRuleService(FishingRuleOptions options, IFishingContentSource content,
    IPackageOpeningRuleService rolls, IItemPlacementRuleService placements)
{
    internal static readonly TimeSpan OnlineSampleInterval = TimeSpan.FromSeconds(10);

    internal ValueTask<FishingDefinition?> DefinitionAsync(CancellationToken ct) => content.LoadAsync(ct);

    internal bool MeetsLevel(int level) => level >= options.MinimumLevel;
    internal static bool IsPondArea(TownAreaKey? area) => area is
        { TownId: FishingTownNpcRuleService.TownId, AreaId: FishingTownNpcRuleService.AreaId, Instance: 0 };

    internal static bool IsFishingShop(int npcId, int? shopId) =>
        npcId == FishingTownNpcRuleService.MerchantNpcId || shopId == FishingTownNpcRuleService.MerchantShopId;

    internal static bool IsFishingMerchant(int npcId, int? shopId) =>
        npcId == FishingTownNpcRuleService.MerchantNpcId && (shopId is null || shopId == FishingTownNpcRuleService.MerchantShopId);

    internal static bool IsPondBaitSlot(BusinessSlot slot) => slot.Space.IsCarriedItemSpace();

    internal bool CanSettlePond(FishingDay state, DateTimeOffset now) =>
        state.LastCatch is not { } last || (now - last).TotalSeconds >= options.WaitSeconds;

    internal static ImmutableArray<ItemDeliveryGrant> StarterBait(FishingDefinition pond) =>
        [.. pond.Tiers.Take(pond.Steps.Length).Select(tier => new ItemDeliveryGrant(tier.BaitId, 1))];

    internal static FishingDay SampleOnline(FishingDefinition pond, FishingDay state, string session, DateTimeOffset now)
    {
        if (state.Claimed >= pond.Steps.Length) return state;
        var seconds = now.ToUnixTimeSeconds();
        if (seconds <= state.SampleAt) return state;
        var delta = seconds - state.SampleAt;
        var credited = state.SampleSession == session && delta <= 30 ? delta : 0;
        return state with
        {
            SampleSession = session,
            SampleAt = seconds,
            OnlineSeconds = (int)Math.Min(pond.Steps[^1].AtSeconds, state.OnlineSeconds + credited),
        };
    }

    internal static FishingBaitView ProjectBait(FishingDefinition pond, FishingDay state)
    {
        if (state.Claimed < 0 || state.Claimed >= pond.Steps.Length) return new(false, 0, -1);
        var start = state.Claimed == 0 ? 0 : pond.Steps[state.Claimed - 1].AtSeconds;
        var threshold = pond.Steps[state.Claimed].AtSeconds;
        var elapsed = Math.Clamp(state.OnlineSeconds - start, 0, threshold - start);
        return new(state.OnlineSeconds >= threshold, (uint)elapsed, (sbyte)state.Claimed);
    }

    internal static (FishingDay Next, ItemDeliveryGrant Reward)? PlanBaitClaim(FishingDefinition pond, FishingDay state)
    {
        if (!ProjectBait(pond, state).Ready) return null;
        var step = pond.Steps[state.Claimed];
        return (state with { Claimed = state.Claimed + 1 }, new(step.BaitId, step.Count));
    }

    private static bool IsUsablePondBait(ItemSnapshot bait, DateTimeOffset now) =>
        bait is { IsPile: true, Count: > 0, IsMirror: false, EquipmentLockId: 0, SortLockFlag: 0 }
        && !bait.Lifetime.IsExpired(now);

    internal async ValueTask<ManagedEventAvailability> CheckAvailabilityAsync(
        DateTimeOffset now, CancellationToken ct)
    {
        if (!options.IsValid) return new("钓鱼参数超出允许范围。");
        if (await DefinitionAsync(ct).ConfigureAwait(false) is not { } pond)
            return new("钓鱼需要完整的四档鱼饵与奖池、三档在线奖励及钓鱼精灵的鱼种兑换链。");
        foreach (var id in pond.Tiers.Select(t => t.BaitId).Concat(pond.Fish).Append(pond.Can).Append(pond.RareBag))
        {
            var placement = await placements.PlacementForAsync(id, ct);
            if (placement is null || placement.WorldClass != ItemWorldClass.Interchangeable
                || !placement.Destination.Space.IsCarriedItemSpace())
                return new($"钓鱼道具 {id} 缺少普通背包模板。");
            if (ItemLifetime.At(placement.Lifetime.AbsoluteExpiration).IsExpired(now))
                return new($"钓鱼道具 {id} 已超过内容档案规定的期限。");
        }
        return new(null);
    }

    internal ImmutableArray<ItemDeliveryGrant> PreparePondRewards(FishingDefinition pond,
        ItemSnapshot bait, DateTimeOffset now, int seed)
    {
        if (!IsUsablePondBait(bait, now)
            || pond.Tiers.FirstOrDefault(t => t.BaitId == bait.ItemId) is not { Pool: var pool }) return [];

        // The same-period announcement promises a can. The first PVF group also references
        // a client-side music-box effect, not an inventory item. Leave that effect disabled.
        var items = rolls.Roll(pool with { Pools = pool.Pools.RemoveAt(0) }, OpeningDraw.Plain, seed);
        return [new(pond.Can, 1), .. items.Where(reward => reward.ItemId != pond.NoCatch)
            .Select(reward => new ItemDeliveryGrant(reward.ItemId, reward.Count))];
    }
}

internal sealed record FishingRuleOptions(int MinimumLevel, int WaitSeconds)
{
    internal bool IsValid => MinimumLevel is > 0 and <= 86 && WaitSeconds is >= 1 and <= 60;
}
