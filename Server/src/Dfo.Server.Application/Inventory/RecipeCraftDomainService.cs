using System.Collections.Immutable;
using Dfo.Server.Abstractions.ExpertJobs;
using Dfo.Server.Data.ExpertJobs;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.ServerBroadcast;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class RecipeCraftRuleService(IRecipeContentSource content, IEquipmentDefinitionSource equipment) : IRecipeCraftRuleService
{
    public async ValueTask<RecipePlan> GetResultAsync(int drawingId, CancellationToken ct) =>
        await content.GetAsync(drawingId, ct).ConfigureAwait(false)
        ?? throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Unsupported drawing.");

    /// <remarks>
    /// The only probabilistic shape with evidence is the requiem drawing: exactly one equipment input, exactly one
    /// equipment product, <c>[maintain ability] normal</c>, and a fail output that hands that same input back.
    /// The drawing text promises the product is sealed and keeps reinforcement, amplification, forging and enchantment.
    /// </remarks>
    public async ValueTask<RecipeEquipmentUpgrade> EquipmentUpgradeAsync(RecipePlan plan, CancellationToken ct)
    {
        var chance = plan.Chance;
        if (plan.EquipmentChange is null && chance is not { MaintainAbility: true }
            || plan.EquipmentChange is not null && chance is not null)
            throw Unsupported("Not an equipment upgrade recipe.");
        var pieces = new List<RecipeAmount>();
        foreach (var input in plan.Required)
            if (await equipment.GetEquipmentAsync(input.ItemId, ct).ConfigureAwait(false) is not null) pieces.Add(input);
        if (pieces is not [{ Count: 1 } source] || plan.Produced is not [{ Count: 1 } product])
            throw Unsupported("An upgrade recipe needs one equipment input and one product.");
        var from = await equipment.GetEquipmentAsync(source.ItemId, ct).ConfigureAwait(false);
        var to = await equipment.GetEquipmentAsync(product.ItemId, ct).ConfigureAwait(false);
        if (from is null || to is null || source.ItemId == product.ItemId)
            throw Unsupported("Missing or identical equipment templates.");
        if (plan.EquipmentChange is { } change)
            return RecipeEquipmentConversion.Resolve(change, source.ItemId, from, product.ItemId, to);
        if (chance is null || chance.FailOutputs.Where(x => x.ItemId == source.ItemId).ToArray() is not [{ Count: 1 }])
            throw Unsupported("An upgrade recipe must hand its equipment back on failure.");
        return new(source.ItemId, product.ItemId, to.AttachType == "sealing", to.MaxDurability, from.MaxDurability,
            chance.SuccessPerTenThousand, chance.FailOutputs.Where(x => x.ItemId != source.ItemId).ToImmutableArray());
    }

    /// <remarks>A21 refuses both locally before sending (compound pre-check); the server codes are 0x13 and 0xD9.</remarks>
    public OpeningRejection AdmitUpgradeInput(RecipeEquipmentUpgrade upgrade, ItemSnapshot piece) =>
        EquipmentAmplification.IsUnpurified(piece) ? OpeningRejection.EquipmentUnpurified
        : upgrade.SourceMaxDurability is { } full && piece.Durability < full ? OpeningRejection.EquipmentUnrepaired
        : OpeningRejection.None;

    private static OpeningRejectedException Unsupported(string detail) => new(OpeningRejection.UnsupportedContent, detail);
}

internal sealed class RecipeChanceRollSource : IRecipeChanceRollSource
{
    public int Next() => Random.Shared.Next(10000);
}

internal sealed class RecipeCraftDomainService(IOpeningInventoryDomainService inventory,
    IRecipeCraftRuleService rules, IPackageOpeningRuleService rewards,
    ICharacterBusinessInventoryDomainService bags, IBusinessInventorySlotDomainService slots, IOpeningEffectPlanRuleService plans,
    IEquipmentDomainService equipments, IRecipeChanceRollSource rolls, IEventService events,
    IExpertJobQueryDomainService jobs, ItemMakingDomainService making) : IRecipeCraftDomainService
{
    public async ValueTask<RecipeCraftReceipt> RefreshAsync(RecipeCraftReceipt receipt, CancellationToken ct)
    {
        var session = receipt.Inventory.Session;
        var updated = ImmutableArray.CreateBuilder<OpeningInventoryUpdate>();
        var cleared = ImmutableArray.CreateBuilder<BusinessSlot>();
        foreach (var slot in receipt.Inventory.Updates.Select(x => x.Slot).Concat(receipt.Inventory.Cleared).Distinct())
        {
            var item = await slots.Get(session.CharacterId, slot).Container.GetAsync(slot.Index, ct).ConfigureAwait(false);
            if (item is null) cleared.Add(slot); else updated.Add(new(slot, item.ItemUid, item.Snapshot));
        }
        return receipt with { ItemMaking = null, MaterialsSaved = 0, Inventory = receipt.Inventory with { Updates = updated.ToImmutable(), Cleared = cleared.ToImmutable() } };
    }

    public async ValueTask<RecipeCraftReceipt> CraftAsync(SelectedSessionIdentity session, BusinessSlot drawing,
        int quantity, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        if (quantity is < 1 or > 1000 || !drawing.Space.IsCarriedItemSpace())
            throw new OpeningRejectedException(OpeningRejection.InvalidRequest, "Invalid crafting quantity or drawing slot.");
        var source = await inventory.SourceAsync(session, drawing, now, ct).ConfigureAwait(false);
        var useRule = await plans.SourceRuleAsync(source.ItemId, ct).ConfigureAwait(false);
        var plan = await rules.GetResultAsync(source.ItemId, ct).ConfigureAwait(false);
        if (plan.SingleAttempt && quantity != 1)
            throw new OpeningRejectedException(OpeningRejection.InvalidRequest, "Equipment drawings craft one piece at a time.");
        if (plan.DisjointerLevel > 0)
        {
            var job = await jobs.ReadAsync(session.CharacterId, ct).ConfigureAwait(false);
            if (job.Type != ExpertJobType.Disjointer
                || await jobs.DescribeAsync(job, ct).ConfigureAwait(false) is not { } progress
                || progress.Level < plan.DisjointerLevel)
                throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Disassembler level is too low.");
        }
        if (!plan.MaterialsOnly && useRule.IsConsumedOnUse && source.Count < quantity)
            throw new OpeningRejectedException(OpeningRejection.MissingMaterial, "Insufficient drawing count.");
        if (plan.Chance is not null || plan.EquipmentChange is not null)
            return await UpgradeAsync(session, drawing, source, useRule, plan, quantity, now, footprint, ct).ConfigureAwait(false);
        return await CraftStackablesAsync(session, plan, quantity, now, footprint, new(drawing, source), useRule, ct)
            .ConfigureAwait(false);
    }

    public async ValueTask<RecipeCraftReceipt> CraftByProductAsync(SelectedSessionIdentity session, int productId,
        int quantity, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        if (quantity is < 1 or > 1000)
            throw new OpeningRejectedException(OpeningRejection.InvalidRequest, "Invalid material craft quantity.");
        var plan = await rules.GetResultAsync(productId, ct).ConfigureAwait(false);
        if (!plan.MaterialsOnly || plan.Produced is not [{ ItemId: var result }] || result != productId)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "No materials-only recipe for this product.");
        return await CraftStackablesAsync(session, plan, quantity, now, footprint, null, null, ct).ConfigureAwait(false);
    }

    private async ValueTask<RecipeCraftReceipt> CraftStackablesAsync(SelectedSessionIdentity session, RecipePlan plan, int quantity,
        DateTimeOffset now, IEffectFootprintRecorder footprint, OpeningHeldItem? drawing, ItemUseRule? useRule, CancellationToken ct)
    {
        if (plan.Required.IsDefaultOrEmpty || plan.Produced.IsDefaultOrEmpty
            || plan.Required.Length > 64 || plan.Produced.Length > 64
            || plan.Required.Concat(plan.Produced).Any(x => x.ItemId <= 0 || x.Count <= 0)
            || drawing is not null && drawing.Item.Snapshot.EquipmentLockId != 0)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid or locked recipe.");
        // Prefer the selected drawing; otherwise consuming another pile could leave the selected drawing untouched.
        var standing = new List<OpeningHeldItem>();
        if (drawing is not null) standing.Add(drawing);
        foreach (var space in new[] { BusinessInventorySpace.QuickSlot, BusinessInventorySpace.Consumable,
            BusinessInventorySpace.Material, BusinessInventorySpace.Quest, BusinessInventorySpace.ExpertMaterial,
            BusinessInventorySpace.SharedMaterial })
        {
            if (space == BusinessInventorySpace.Quest && plan.MaterialsOnly) continue;
            var bag = bags.GetStore(session.CharacterId, BusinessInventoryOwnership.StoreOf(space)).FindContainer(space);
            if (bag is null) continue;
            standing.AddRange((await bag.GetAllAsync(ct).ConfigureAwait(false))
                .Where(x => new BusinessSlot(space, x.SlotIndex) != drawing?.Slot)
                .Select(x => new OpeningHeldItem(new BusinessSlot(space, x.SlotIndex), x)));
        }
        var costs = plan.MaterialsOnly
            ? plans.MaterialCosts(plan.Required, quantity, standing, now)
            : plans.RecipeCosts(plan, drawing!.Item.ItemId, useRule!, quantity, standing, now);
        var outputs = plan.Produced.GroupBy(x => x.ItemId)
            .Select(g => new OpeningReward(g.Key, checked((int)(g.Sum(x => (long)x.Count) * quantity)))).ToArray();
        ItemMakingDecision? decision = null;
        var saved = 0;
        if (plan.ItemMaking is { } requirement)
        {
            if (drawing is null || plan.MaterialsOnly || !plan.SingleAttempt || quantity != 1
                || outputs is not [{ Count: 1 }] || useRule is not { IsConsumedOnUse: true })
                throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid equipment drawing.");
            decision = await making.PrepareAsync(session.CharacterId, requirement, ct).ConfigureAwait(false);
            outputs[0] = outputs[0] with { Upgrade = decision.Upgrade };
            if (decision.Bonus.SavedPercent > 0)
            {
                // Require every material up front. Settle the rebate as a net debit in the same slots,
                // so no second grant, free bag slot or change of ownership is needed.
                var net = plan.Required.GroupBy(x => x.ItemId)
                    .Select(g => new RecipeAmount(g.Key, g.Sum(x => x.Count)))
                    .Select(decision.Bonus.NetCost).ToImmutableArray();
                saved = checked((int)(plan.Required.Sum(x => (long)x.Count) - net.Sum(x => (long)x.Count)));
                if (saved > 0)
                    costs = plans.RecipeCosts(plan with { Required = net }, drawing.Item.ItemId, useRule, 1, standing, now);
            }
        }
        var grants = await rewards.PrepareAsync(outputs, now, ct).ConfigureAwait(false);
        if (decision is not null && grants is not [{ Reward.Count: 1, Item.Placement.WorldClass: ItemWorldClass.Equipment,
            Item.Placement.Destination.Space: BusinessInventorySpace.CarriedEquipment }])
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Drawing must produce one carried equipment piece.");
        if (decision is { Bonus.QualityFloor: > 0 })
        {
            var seed = EquipmentQualitySeeds.WithFloor(EquipmentQualitySeeds.NewRandom(), decision.Bonus.QualityFloor);
            grants = grants.SetItem(0, grants[0] with { FixedInstanceValue = seed });
        }
        if (grants.Any(g => g.Item.PremiumType != 0 || g.Item.Placement.Destination.Space == BusinessInventorySpace.SharedMaterial
            || g.Item.Placement.WorldClass is ItemWorldClass.Avatar or ItemWorldClass.Creature
            || g.Item.Placement.Destination.Space == BusinessInventorySpace.VirtualResource))
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Unsupported crafting output family.");
        var effects = plan.MaterialsOnly
            ? plans.MaterialCraftEffects(costs, grants.Single()).ToArray()
            : plans.Build(drawing!.Item.ItemId, useRule!, costs.Items, grants, [], now)
                .Select(x => x is GrantPreparedItemEffect g ? g with { DeliveryMode = ItemDeliveryMode.InventoryOnly } : x).ToArray();
        var applied = await inventory.ApplyAsync(session, effects, now, footprint, ct).ConfigureAwait(false);
        var receipt = applied.Inventory;
        if (costs.Items.Length > byte.MaxValue || receipt.Rewards.Length > byte.MaxValue)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Crafting receipt exceeds the wire limit.");
        if (decision is not null)
            await making.ApplyAsync(session.CharacterId, decision, ct).ConfigureAwait(false);
        return new(receipt, costs.Items) { ItemMaking = decision?.Change, MaterialsSaved = saved };
    }

    /// <summary>
    /// One equipment conversion. Only the requiem family rolls for success and has failure grants.
    /// The input piece is transformed in place, outside the stackable cost and reward lists.
    /// </summary>
    private async ValueTask<RecipeCraftReceipt> UpgradeAsync(SelectedSessionIdentity session, BusinessSlot drawing,
        ItemReference source, ItemUseRule useRule, RecipePlan plan, int quantity, DateTimeOffset now,
        IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        // A21 fixes the craftable count at 1 when the product is equipment.
        if (quantity != 1) throw new OpeningRejectedException(OpeningRejection.InvalidRequest, "Upgrade drawings craft one piece at a time.");
        if (source.Snapshot.EquipmentLockId != 0)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Locked drawing.");
        var upgrade = await rules.EquipmentUpgradeAsync(plan, ct).ConfigureAwait(false);
        var bag = bags.GetStore(session.CharacterId, BusinessInventoryStoreKind.Item).FindContainer(BusinessInventorySpace.CarriedEquipment)
            ?? throw new OpeningRejectedException(OpeningRejection.MissingMaterial, "No equipment bag.");
        // The client refuses locally when the bag holds more than one candidate; the server does not guess either.
        var candidates = (await bag.GetAllAsync(ct).ConfigureAwait(false)).Where(x => x.ItemId == upgrade.SourceItemId && !x.IsPile).ToArray();
        if (candidates.Length == 0) throw new OpeningRejectedException(OpeningRejection.MissingMaterial, "The equipment input is not in the equipment bag.");
        if (candidates.Length > 1) throw new OpeningRejectedException(OpeningRejection.InvalidChoice, "Several pieces match the equipment input.");
        var pieceSlot = new BusinessSlot(BusinessInventorySpace.CarriedEquipment, candidates[0].SlotIndex);
        var instance = await equipments.Of(session.CharacterId).FindAtAsync(pieceSlot, ct).ConfigureAwait(false)
            ?? throw new OpeningRejectedException(OpeningRejection.MissingMaterial, "The equipment input is gone.");
        var piece = await instance.ReadAsync(ct).ConfigureAwait(false);
        if (piece.Snapshot.IsMirror || piece.Snapshot.EquipmentLockId != 0 || piece.Snapshot.SortLockFlag != 0
            || piece.Snapshot.Lifetime.IsExpired(now))
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "The equipment input is locked or expired.");
        var admission = rules.AdmitUpgradeInput(upgrade, piece.Snapshot);
        if (admission != OpeningRejection.None)
            throw new OpeningRejectedException(admission, "The equipment input is not admitted.");

        var standing = new List<OpeningHeldItem> { new(drawing, source) };
        foreach (var space in new[] { BusinessInventorySpace.QuickSlot, BusinessInventorySpace.Consumable,
            BusinessInventorySpace.Material, BusinessInventorySpace.Quest, BusinessInventorySpace.ExpertMaterial,
            BusinessInventorySpace.SharedMaterial })
        {
            var container = bags.GetStore(session.CharacterId, BusinessInventoryOwnership.StoreOf(space)).FindContainer(space);
            if (container is null) continue;
            standing.AddRange((await container.GetAllAsync(ct).ConfigureAwait(false))
                .Where(x => new BusinessSlot(space, x.SlotIndex) != drawing)
                .Select(x => new OpeningHeldItem(new BusinessSlot(space, x.SlotIndex), x)));
        }
        var others = plan with { Required = plan.Required.Where(x => x.ItemId != upgrade.SourceItemId).ToImmutableArray() };
        var costs = plans.RecipeCosts(others, source.ItemId, useRule, 1, standing, now);
        // A deterministic transformation can advance the same craft as a new piece. Its
        // reinforcement comes exclusively from the input and the conversion's own table.
        var growth = plan.EquipmentChange is { MakingCategory: { } category } conversion
            ? await making.PrepareAsync(session.CharacterId, new(category, conversion.MakingLevel), ct, conversion: true).ConfigureAwait(false)
            : null;
        var succeeded = plan.Chance is null || rolls.Next() < upgrade.SuccessPerTenThousand;
        var convert = plan.EquipmentChange is { } change
            ? RecipeEquipmentConversion.Prepare(change, upgrade, piece.Snapshot, change.Tables is null ? 0 : rolls.Next())
            : null;
        var grants = succeeded || upgrade.FailGrants.IsDefaultOrEmpty ? ImmutableArray<OpeningPreparedGrant>.Empty
            : await rewards.PrepareAsync(upgrade.FailGrants.Select(x => new OpeningReward(x.ItemId, x.Count)).ToArray(), now, ct).ConfigureAwait(false);
        var effects = plans.Build(source.ItemId, useRule, costs.Items, grants, [], now)
            .Select(x => x is GrantPreparedItemEffect g ? g with { DeliveryMode = ItemDeliveryMode.InventoryOnly } : x).ToArray();
        var applied = (await inventory.ApplyAsync(session, effects, now, footprint, ct).ConfigureAwait(false)).Inventory;
        if (costs.Items.Length > byte.MaxValue || applied.Rewards.Length > byte.MaxValue)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Crafting receipt exceeds the wire limit.");
        if (!succeeded) return new(applied, costs.Items);

        // Only the probabilistic requiem drawing explicitly promises a newly sealed product.
        var after = (await instance.TransformAsync(upgrade.OutputItemId, convert ?? (transformed => transformed with
        {
            SealFlag = upgrade.OutputSealed ? (byte)1 : transformed.SealFlag,
            Durability = upgrade.OutputMaxDurability ?? transformed.Durability,
        }), ct).ConfigureAwait(false)).Snapshot;
        if (growth is not null)
            await making.ApplyAsync(session.CharacterId, growth, ct).ConfigureAwait(false);
        var display = new OpeningRewardDisplay(pieceSlot, after.ItemId, 1, after.Durability, 0, after.ExpireTime, after);
        if (plan.Broadcast)
            await events.EnqueueAsync(new RecipeCraftAnnounced(session.CharacterId, after.ItemId, after.ReinforcementLevel), ct)
                .ConfigureAwait(false);
        return new(applied with
        {
            Updates = applied.Updates.Add(new(pieceSlot, piece.ItemUid, after)),
            Rewards = applied.Rewards.Add(display),
            Replaced = applied.Replaced.Add(pieceSlot),
        }, costs.Items) { Upgraded = pieceSlot, ItemMaking = growth?.Change };
    }
}
