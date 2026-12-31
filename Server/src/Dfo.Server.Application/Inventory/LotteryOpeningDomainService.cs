using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.PremiumContracts;
using Dfo.Server.Abstractions.ServerBroadcast;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.PremiumContracts.Features;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class LotteryRandomSource : ILotteryRandomSource
{
    public long NextInt64(long exclusiveUpperBound) => Random.Shared.NextInt64(exclusiveUpperBound);
}

internal sealed class LotteryRuleService(ILotteryDefinitionCache cache, ILotteryRandomSource random) : ILotteryRuleService
{
    public void RequireDeclared(int potItemId) => _ = cache.GetRequired(potItemId);

    public OpeningReward Roll(int potItemId)
    {
        var definition = cache.GetRequired(potItemId);
        var ends = definition.CumulativeWeights;
        if (!definition.Diagnostics.IsEmpty || definition.Pools.Length != 1 || definition.Pools[0].Draws != 1
            || ends.IsEmpty || ends.Length != definition.Pools[0].Choices.Length || ends[^1] <= 0)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, $"Pot {potItemId} has no valid weighted pool.");
        var ticket = random.NextInt64(ends[^1]);
        if (ticket < 0 || ticket >= ends[^1]) throw new InvalidOperationException("Lottery random source returned an out-of-range ticket.");
        // First cumulative bound strictly greater than ticket; repeated bounds skip zero weights.
        var low = 0;
        var high = ends.Length - 1;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (ticket < ends[mid]) high = mid;
            else low = mid + 1;
        }
        return definition.Pools[0].Choices[low].Reward;
    }

    public int DrawRemaining(OpeningPackageDefinition definition, IReadOnlySet<int> claimed)
    {
        if (definition.LotteryProgress is not { } policy || definition.Pools is not [{ Draws: 1 } pool])
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Expected a progress lottery.");
        var choices = pool.Choices;
        if (claimed.Count >= policy.ResetAfter || claimed.Any(i => i < 0 || i >= choices.Length))
            throw new OpeningRejectedException(OpeningRejection.StateChanged, "Lottery progress does not match the pool.");
        long total = 0;
        for (var i = 0; i < choices.Length; i++)
            if (!claimed.Contains(i)) total += choices[i].Weight;
        if (total <= 0) throw new OpeningRejectedException(OpeningRejection.StateChanged, "No lottery reward remains.");
        var ticket = random.NextInt64(total);
        if (ticket < 0 || ticket >= total) throw new OpeningRejectedException(OpeningRejection.StateChanged, "Invalid lottery ticket.");
        for (var i = 0; i < choices.Length; i++)
            if (!claimed.Contains(i) && (ticket -= choices[i].Weight) < 0) return i;
        throw new OpeningRejectedException(OpeningRejection.StateChanged, "Lottery weights did not cover the ticket.");
    }

    // 70 CUser::lottery_item: with the quick bar full, the equipment, material and expert material
    // tabs each need an empty slot, and the consumable tab too while more pots remain stacked.
    // Equipment is always checked before drawing so acceptance does not depend on which prize is rolled.
    public System.Collections.Immutable.ImmutableArray<OpeningRoomRequirement> RoomBeforeDrawing(bool quickBarFull, int potCount)
    {
        var result = System.Collections.Immutable.ImmutableArray.CreateBuilder<OpeningRoomRequirement>();
        result.Add(new(BusinessInventorySpace.CarriedEquipment, 1));
        if (quickBarFull)
        {
            if (potCount > 1) result.Add(new(BusinessInventorySpace.Consumable, 1));
            result.Add(new(BusinessInventorySpace.Material, 1));
            result.Add(new(BusinessInventorySpace.ExpertMaterial, 1));
        }
        return result.ToImmutable();
    }
}

internal sealed class LotteryOpeningDomainService(IOpeningInventoryDomainService inventory,
    IPackageOpeningRuleService rules, ILotteryRuleService selector, ICharacterDomainService characters,
    IDomainTransactionAccessor transactions, TimeProvider clock,
    IPremiumServiceRuleService premiumRules, IPremiumServiceUsageDomainService usage, IOpeningEffectPlanRuleService plans,
    IServerBroadcastRuleService broadcasts, IEventService events, ICharacterBusinessInventoryDomainService bags,
    IAccountLotteryProgressTable progress)
    : ILotteryOpeningDomainService
{
    public async ValueTask<LotteryOpeningResult> ExecuteAsync(SelectedSessionIdentity session, BusinessSlot slot,
        ushort mode, IEffectFootprintRecorder footprint, CancellationToken token)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        _ = transactions.Current ?? throw new InvalidOperationException("Lottery requires a transaction.");
        var now = clock.GetUtcNow();
        if (mode > 1) throw Reject("Invalid lottery mode.");
        var sourceSlot = slot;
        var source = await inventory.SourceAsync(session, sourceSlot, now, token).ConfigureAwait(false);
        selector.RequireDeclared(source.ItemId); // No on-demand PVF fallback for an unknown pot.
        var definition = await rules.DefinitionAsync(source.ItemId, OpeningPackageKind.Lottery, token).ConfigureAwait(false);
        if (definition.Pools.Length != 1 || definition.Pools[0].Draws != 1)
            throw Reject("Unsupported lottery layout.");
        var useRule = await plans.SourceRuleAsync(source.ItemId, token).ConfigureAwait(false);
        ContractConsumption? quota = null;
        if (mode == 1)
        {
            if (!premiumRules.SupportsDoublePot(source.ItemId))
                throw Reject("Pot is not eligible for double rewards.");
            quota = await usage.DecideAsync(new(session.AccountId, session.CharacterId), DoublePotContract.Use, now, token)
                .ConfigureAwait(false)
                ?? throw new OpeningRejectedException(OpeningRejection.PremiumUnavailable,
                    "Double pot subscription or daily quota unavailable.");
        }
        var quickBarFull = await inventory.EmptySlotCountAsync(session, BusinessInventorySpace.QuickSlot, token).ConfigureAwait(false) <= 0;
        await inventory.RequireRoomAsync(session, selector.RoomBeforeDrawing(quickBarFull, source.Count), token).ConfigureAwait(false);
        int? index = null;
        int claimedCount = 0;
        if (definition.LotteryProgress is not null)
        {
            if (mode != 0) throw Reject("Progress lotteries only support single draws.");
            var rows = await progress.ReadAsync(session.AccountId, token).ConfigureAwait(false);
            var claimed = rows.Where(r => r.ItemTemplateId == source.ItemId).Select(r => r.RewardIndex).ToHashSet();
            claimedCount = claimed.Count;
            index = selector.DrawRemaining(definition, claimed);
        }
        var reward = index is int chosen ? definition.Pools[0].Choices[chosen].Reward : selector.Roll(source.ItemId);
        var goldReward = reward.ItemId == 0 && reward.Count > 0;
        if (goldReward && mode != 0) throw Reject("Gold pots have no double opening.");
        var grants = await rules.PrepareAsync([reward], now, token).ConfigureAwait(false);
        var prepared = grants[0];
        var equipmentReward = !goldReward && IsSupportedEquipment(prepared);
        var stackableReward = !goldReward && (IsSupportedStackable(prepared)
            || index.HasValue && (prepared.Item.Placement.Destination.Space == BusinessInventorySpace.VirtualResource
                || prepared.Item.Placement.Destination.Space == BusinessInventorySpace.CreatureConsumable
                    && prepared.Item.Placement.WorldClass == ItemWorldClass.Interchangeable)
                && prepared.Item.PremiumType == 0 && !prepared.Item.ExpandsWhenGranted);
        if (!goldReward && !equipmentReward && !stackableReward)
            throw Reject($"This lottery result variant is not supported yet (pot={source.ItemId}, reward={reward.ItemId}, count={reward.Count}).");
        if (equipmentReward && reward.Count != 1)
            throw Reject($"Only one equipment result per pot is supported (pot={source.ItemId}, reward={reward.ItemId}, count={reward.Count}).");
        if (!equipmentReward && mode != 0)
            throw Reject($"Only single-equipment pots support double opening (pot={source.ItemId}, reward={reward.ItemId}).");
        if (equipmentReward && mode == 1)
            grants = [prepared with { Reward = prepared.Reward with { Count = 2 } }];
        var consumed = plans.SourceCosts(sourceSlot, source.ItemId, useRule, definition.SourceCount);
        if (definition.MaterialItemId != 0)
            consumed = consumed.AddRange(plans.MaterialCosts([new RecipeAmount(definition.MaterialItemId, definition.MaterialCount)],
                1, await HeldAsync(session, token).ConfigureAwait(false), now).Items);
        var plan = plans.Build(source.ItemId, useRule, consumed,
            grants, [], now, gold: definition.GoldCost, quota: quota);
        var applied = await inventory.ApplyAsync(session, plan, now, footprint, token).ConfigureAwait(false);
        var receipt = applied.Inventory;
        var gold = applied.Applied.Changes<GoldEffectChange>().LastOrDefault()?.Remaining
            ?? await characters.Get(session.CharacterId).GoldAsync(token).ConfigureAwait(false);
        var validReceipt = goldReward
            ? receipt.Rewards.Length == 1 && receipt.Rewards[0].ItemId == 0 && receipt.Rewards[0].Count == reward.Count
            : equipmentReward
                ? receipt.Rewards.Length == (mode == 1 ? 2 : 1)
                    && receipt.Rewards.All(x => x.ItemId == reward.ItemId && x.Count == 1 && x.Slot is not null && x.Snapshot is not null)
                : receipt.Rewards.Length >= 1
                    && receipt.Rewards.All(x => x.ItemId == reward.ItemId && x.Count > 0 && x.Slot is not null
                        && (x.Snapshot is not null || x.Slot.Value.Space == BusinessInventorySpace.VirtualResource
                            && receipt.Updates.Count(u => u.Slot == x.Slot) == 1))
                    && receipt.Rewards.Sum(x => (long)x.Count) == reward.Count;
        if (!validReceipt)
            throw Reject("Unexpected lottery receipt layout.");
        // Pot pools carry no broadcast column; the 70 server announced by the prize's rarity instead.
        if (equipmentReward && await broadcasts.IsNotableLotteryPrizeAsync(reward.ItemId, token).ConfigureAwait(false))
            await events.EnqueueAsync(new BoxRewardAnnounced(session.CharacterId, source.ItemId, reward.ItemId), token).ConfigureAwait(false);
        LotteryProgressSnapshot? snapshot = null;
        if (index is int won && definition.LotteryProgress is { } rule)
        {
            if (claimedCount + 1 == rule.ResetAfter)
            {
                if (await progress.ClearAsync(session.AccountId, source.ItemId, token).ConfigureAwait(false) != claimedCount)
                    throw Reject("Lottery progress changed during automatic reset.");
            }
            else if (await progress.ClaimAsync(session.AccountId, source.ItemId, won, token).ConfigureAwait(false) != 1)
                throw Reject("Lottery claim failed.");
            snapshot = await SnapshotAsync(session.AccountId, source.ItemId, won, token).ConfigureAwait(false);
        }
        return new(receipt, slot, gold) { Progress = snapshot };
    }

    public async ValueTask<LotteryResetResult> ResetAsync(SelectedSessionIdentity session, BusinessSlot slot,
        int itemId, IEffectFootprintRecorder footprint, CancellationToken token)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        _ = transactions.Current ?? throw new InvalidOperationException("Lottery reset requires a transaction.");
        var source = await inventory.SourceAsync(session, slot, clock.GetUtcNow(), token).ConfigureAwait(false);
        if (source.ItemId != itemId) throw Reject("Lottery slot changed.");
        selector.RequireDeclared(itemId);
        var definition = await rules.DefinitionAsync(itemId, OpeningPackageKind.Lottery, token).ConfigureAwait(false);
        if (definition.LotteryProgress is not { ResetGold: > 0 } policy) throw Reject("Manual reset unavailable.");
        // Clearing first rejects a repeated click before charging. Insufficient gold rolls the delete back.
        if (await progress.ClearAsync(session.AccountId, itemId, token).ConfigureAwait(false) == 0)
            throw Reject("No claims to reset.");
        var gold = await characters.Get(session.CharacterId).TrySpendGoldAsync(policy.ResetGold, token).ConfigureAwait(false)
            ?? throw new OpeningRejectedException(OpeningRejection.MissingMaterial, "Insufficient gold for reset.");
        return new(gold, await SnapshotAsync(session.AccountId, itemId, null, token).ConfigureAwait(false));
    }

    private async ValueTask<LotteryProgressSnapshot> SnapshotAsync(AccountId account, int item, int? won, CancellationToken token)
    {
        var rows = await progress.ReadAsync(account, token).ConfigureAwait(false);
        var entries = rows.GroupBy(r => r.ItemTemplateId)
            .Select(g => new AccountLotteryProgressEntryState(g.Key, g.Select(r => checked((byte)r.RewardIndex)).ToArray()))
            .ToList();
        if (entries.All(e => e.ItemTemplateId != item)) entries.Add(new(item, []));
        return new(item, won, entries);
    }
    private static bool IsSupportedEquipment(OpeningPreparedGrant grant) =>
        grant.Item.Placement.WorldClass == ItemWorldClass.Equipment
        && grant.Item.Placement.ItemKind == 1
        && grant.Item.PremiumType == 0
        && grant.Item.Placement.Destination.Space == BusinessInventorySpace.CarriedEquipment;

    private static bool IsSupportedStackable(OpeningPreparedGrant grant) =>
        grant.Item.Placement.WorldClass == ItemWorldClass.Interchangeable
        && grant.Item.PremiumType == 0
        && !grant.Item.ExpandsWhenGranted
        && grant.Item.Placement.Destination.Space is BusinessInventorySpace.Consumable
            or BusinessInventorySpace.Material
            or BusinessInventorySpace.Quest
            or BusinessInventorySpace.ExpertMaterial;
    private async ValueTask<List<OpeningHeldItem>> HeldAsync(SelectedSessionIdentity session, CancellationToken token)
    {
        var held = new List<OpeningHeldItem>();
        foreach (var space in new[] { BusinessInventorySpace.QuickSlot, BusinessInventorySpace.Consumable,
            BusinessInventorySpace.Material, BusinessInventorySpace.ExpertMaterial, BusinessInventorySpace.SharedMaterial })
        {
            var bag = bags.GetStore(session.CharacterId, BusinessInventoryStoreKind.Item).FindContainer(space);
            if (bag is not null) held.AddRange((await bag.GetAllAsync(token).ConfigureAwait(false))
                .Select(x => new OpeningHeldItem(new(space, x.SlotIndex), x)));
        }
        return held;
    }

    private static OpeningRejectedException Reject(string message) => new(OpeningRejection.StateChanged, message);
}
