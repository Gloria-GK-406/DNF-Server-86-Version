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
        ?? throw Unsupported(content.ExplainRejection(drawingId) ?? "Unsupported drawing.");

    public async ValueTask<RecipePlan> GetByProductAsync(int productId, CancellationToken ct) =>
        await content.GetByProductAsync(productId, ct).ConfigureAwait(false)
        ?? throw Unsupported("Unknown material compound product.");

    public async ValueTask<RecipeEquipmentUpgrade> EquipmentUpgradeAsync(RecipePlan plan, CancellationToken ct)
    {
        var chance = plan.Chance;
        var change = plan.EquipmentChange;
        if (change is null && chance is null || chance is { MaintainAbility: false }
            || plan.Produced is not [{ Count: 1 } product] || plan.ItemMaking is not null)
            throw Unsupported("Expected an equipment conversion with one product.");

        var pieces = new Dictionary<int, EquipmentDefinition>();
        foreach (var input in plan.Required)
        {
            if (await equipment.GetEquipmentAsync(input.ItemId, ct).ConfigureAwait(false) is not { } definition) continue;
            if (input.Count != 1 || !pieces.TryAdd(input.ItemId, definition))
                throw Unsupported("Each equipment input must have a distinct template and quantity one.");
        }

        // CompoundItem carries no instance selector. Distinct template roles must be explicit.
        var primary = change?.PrimaryItemId ?? (pieces.Count == 1 ? pieces.Keys.Single() : 0);
        if (!pieces.Remove(primary, out var from) || primary == product.ItemId
            || await equipment.GetEquipmentAsync(product.ItemId, ct).ConfigureAwait(false) is not { } to)
            throw Unsupported("Missing or ambiguous equipment roles.");
        if (pieces.Any(p => p.Value.IsGrowthEquipment || p.Value.AttachType is not ("trade" or "sealing")))
            throw Unsupported("Unsupported secondary equipment template.");

        var fail = chance?.FailOutputs ?? [];
        var returned = fail.Where(x => x.ItemId == primary).ToArray();
        // The original requiem shape uses an explicit return line; custom conversions keep
        // the primary instance by definition. Neither may mint a copy on failure.
        if ((change is null || returned.Length != 0) && returned is not [{ Count: 1 }])
            throw Unsupported("Invalid equipment return on failure.");
        var resolved = RecipeEquipmentConversion.Resolve(primary, from, product.ItemId, to);
        return resolved with
        {
            SuccessPerTenThousand = chance?.SuccessPerTenThousand ?? 10000,
            SuccessPerMillion = chance?.SuccessPerMillion,
            FailGrants = fail.Where(x => x.ItemId != primary).ToImmutableArray(),
            Sacrifices = pieces.Keys.Select(id => new RecipeAmount(id, 1)).ToImmutableArray()
        };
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
    public int NextMillion() => Random.Shared.Next(1_000_000);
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
        Validate(plan);
        if ((plan.SingleAttempt || plan.Chance is not null) && quantity != 1)
            throw new OpeningRejectedException(OpeningRejection.InvalidRequest, "This drawing requires a single attempt.");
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
        if (plan.EquipmentChange is not null || plan.Chance is { MaintainAbility: true })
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
        var plan = await rules.GetByProductAsync(productId, ct).ConfigureAwait(false);
        Validate(plan);
        if (!plan.MaterialsOnly || plan.Produced is not [{ ItemId: var result }] || result != productId)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "No materials-only recipe for this product.");
        return await CraftStackablesAsync(session, plan, quantity, now, footprint, null, null, ct).ConfigureAwait(false);
    }

    private static void Validate(RecipePlan plan)
    {
        if (plan.GoldCost < 0 || plan.Required.IsDefault || plan.Required.IsEmpty && plan.GoldCost == 0
            || plan.Produced.IsDefaultOrEmpty
            || plan.Required.Length > 64 || plan.Produced.Length > 64
            || plan.Required.Concat(plan.Produced).Any(x => x.ItemId <= 0 || x.Count <= 0)
            || plan.MaterialsOnly && (plan.GoldCost != 0 || plan.Produced.Length != 1 || plan.EquipmentChange is not null
                || plan.Chance is not null || plan.ItemMaking is not null || plan.DisjointerLevel != 0)
            || plan.Broadcast && plan.Produced.Length != 1)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid recipe composition.");
        if (plan.Chance is { } chance && (chance.SuccessPerTenThousand is < 0 or > 10000
            || chance.SuccessPerMillion is < 0 or > 1_000_000 || chance.FailOutputs.IsDefault
            || chance.FailOutputs.Length > 64 || chance.FailOutputs.Any(x => x.ItemId <= 0 || x.Count <= 0)))
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid recipe probability or failure output.");
    }

    private int DrawMillion()
    {
        var result = rolls.NextMillion();
        if (result is < 0 or >= 1_000_000)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid recipe draw.");
        return result;
    }

    private async ValueTask<ImmutableArray<OpeningPreparedGrant>> FailureGrantsAsync(
        ImmutableArray<RecipeAmount> amounts, DateTimeOffset now, CancellationToken ct)
    {
        if (amounts.IsDefaultOrEmpty) return [];
        var grants = await rewards.PrepareAsync(amounts.Select(x => new OpeningReward(x.ItemId, x.Count)).ToArray(), now, ct)
            .ConfigureAwait(false);
        if (grants.Any(g => g.Item.PremiumType != 0 || g.Item.Placement.WorldClass != ItemWorldClass.Interchangeable
            || g.Item.Placement.Destination.Space == BusinessInventorySpace.VirtualResource))
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "A failure may only grant ordinary stackables.");
        return grants;
    }

    private async ValueTask<List<OpeningHeldItem>> GatherAsync(SelectedSessionIdentity session, OpeningHeldItem? drawing,
        bool materialsOnly, CancellationToken ct)
    {
        // Prefer the selected drawing; otherwise consuming another pile could leave the selected drawing untouched.
        var standing = new List<OpeningHeldItem>();
        if (drawing is not null) standing.Add(drawing);
        foreach (var space in new[] { BusinessInventorySpace.QuickSlot, BusinessInventorySpace.Consumable,
            BusinessInventorySpace.Material, BusinessInventorySpace.Quest, BusinessInventorySpace.ExpertMaterial,
            BusinessInventorySpace.SharedMaterial })
        {
            if (space == BusinessInventorySpace.Quest && materialsOnly) continue;
            var bag = bags.GetStore(session.CharacterId, BusinessInventoryOwnership.StoreOf(space)).FindContainer(space);
            if (bag is null) continue;
            standing.AddRange((await bag.GetAllAsync(ct).ConfigureAwait(false))
                .Where(x => new BusinessSlot(space, x.SlotIndex) != drawing?.Slot)
                .Select(x => new OpeningHeldItem(new BusinessSlot(space, x.SlotIndex), x)));
        }
        return standing;
    }

    private async ValueTask<RecipeCraftReceipt> CraftStackablesAsync(SelectedSessionIdentity session, RecipePlan plan, int quantity,
        DateTimeOffset now, IEffectFootprintRecorder footprint, OpeningHeldItem? drawing, ItemUseRule? useRule, CancellationToken ct)
    {
        if (drawing is not null && drawing.Item.Snapshot.EquipmentLockId != 0)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid or locked recipe.");
        if (plan.GoldCost > int.MaxValue / quantity)
            throw new OpeningRejectedException(OpeningRejection.InvalidRequest, "Crafting gold cost overflow.");
        var gold = plan.GoldCost * quantity;
        var standing = await GatherAsync(session, drawing, plan.MaterialsOnly, ct).ConfigureAwait(false);
        var costs = plan.MaterialsOnly
            ? plans.MaterialCosts(plan.Required, quantity, standing, now)
            : plans.RecipeCosts(plan, drawing!.Item.ItemId, useRule!, quantity, standing, now);
        var fullCosts = costs;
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
                var net = decision.Bonus.NetCosts(plan.Required);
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
        if (plan.Chance is { } chance)
        {
            var failure = await FailureGrantsAsync(chance.FailOutputs, now, ct).ConfigureAwait(false);
            if (DrawMillion() >= chance.ThresholdPerMillion)
            {
                var failedEffects = plans.Build(drawing!.Item.ItemId, useRule!, fullCosts.Items, failure, [], now, gold: gold);
                var failed = await inventory.ApplyAsync(session, failedEffects, now, footprint, ct).ConfigureAwait(false);
                return Receipt(failed, fullCosts.Items);
            }
        }
        var effects = plan.MaterialsOnly
            ? plans.MaterialCraftEffects(costs, grants.Single()).ToArray()
            : plans.Build(drawing!.Item.ItemId, useRule!, costs.Items, grants, [], now, gold: gold).ToArray();
        var applied = await inventory.ApplyAsync(session, effects, now, footprint, ct).ConfigureAwait(false);
        var receipt = Receipt(applied, costs.Items);
        if (plan.Broadcast)
        {
            var product = plan.Produced.Single().ItemId;
            var level = applied.Inventory.Rewards.First(x => x.ItemId == product).Snapshot?.ReinforcementLevel ?? 0;
            await events.EnqueueAsync(new RecipeCraftAnnounced(session.CharacterId, product, level), ct).ConfigureAwait(false);
        }
        if (decision is not null)
            await making.ApplyAsync(session.CharacterId, decision, ct).ConfigureAwait(false);
        return receipt with { ItemMaking = decision?.Change, MaterialsSaved = saved };
    }

    private static RecipeCraftReceipt Receipt(OpeningEffectsApplication application, ImmutableArray<OpeningSlotConsumption> consumed)
    {
        if (consumed.Length > byte.MaxValue || application.Inventory.Rewards.Length > byte.MaxValue)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Crafting receipt exceeds the wire limit.");
        return new(application.Inventory, consumed)
        {
            GoldAfter = application.Applied.Changes<GoldEffectChange>().SingleOrDefault()?.Remaining
        };
    }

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
        var carried = await bag.GetAllAsync(ct).ConfigureAwait(false);
        ItemReference Unique(int template)
        {
            // A21 sends only the drawing slot. Do not arbitrarily consume one of two identical blades.
            var candidates = carried.Where(x => x.ItemId == template && !x.IsPile).ToArray();
            if (candidates.Length == 0) throw new OpeningRejectedException(OpeningRejection.MissingMaterial, "Equipment input missing.");
            if (candidates.Length > 1) throw new OpeningRejectedException(OpeningRejection.InvalidChoice, "Ambiguous equipment input.");
            var item = candidates[0];
            var state = item.Snapshot;
            if (state.IsMirror || state.EquipmentLockId != 0 || state.SortLockFlag != 0
                || state.EquipmentUnlockAt is not null || state.Lifetime.IsExpired(now))
                throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Equipment input locked or expired.");
            return item;
        }

        var primary = Unique(upgrade.SourceItemId);
        var pieceSlot = new BusinessSlot(BusinessInventorySpace.CarriedEquipment, primary.SlotIndex);
        var instance = await equipments.Of(session.CharacterId).FindAtAsync(pieceSlot, ct).ConfigureAwait(false)
            ?? throw new OpeningRejectedException(OpeningRejection.MissingMaterial, "The equipment input is gone.");
        var piece = await instance.ReadAsync(ct).ConfigureAwait(false);
        var admission = rules.AdmitUpgradeInput(upgrade, piece.Snapshot);
        if (admission != OpeningRejection.None)
            throw new OpeningRejectedException(admission, "The equipment input is not admitted.");
        if (plan.EquipmentChange is { } conversionRule)
            RecipeEquipmentConversion.Validate(conversionRule, upgrade, piece.Snapshot);

        var secondary = upgrade.Sacrifices.Select(x => Unique(x.ItemId)).ToArray();
        foreach (var other in secondary)
        {
            if (EquipmentAmplification.IsUnpurified(other.Snapshot))
                throw new OpeningRejectedException(OpeningRejection.EquipmentUnpurified, "Unpurified secondary equipment.");
            RecipeEquipmentConversion.ValidateState(other.Snapshot);
        }
        var standing = await GatherAsync(session, new(drawing, source), false, ct).ConfigureAwait(false);
        var equipmentIds = secondary.Select(x => x.ItemId).Append(upgrade.SourceItemId).ToHashSet();
        var others = plan with { Required = plan.Required.Where(x => !equipmentIds.Contains(x.ItemId)).ToImmutableArray() };
        var costs = plans.RecipeCosts(others, source.ItemId, useRule, 1, standing, now);
        var growth = plan.EquipmentChange is { MakingCategory: { } category } conversion
            ? await making.PrepareAsync(session.CharacterId, new(category, conversion.MakingLevel), ct, conversion: true).ConfigureAwait(false)
            : null;
        var failure = await FailureGrantsAsync(upgrade.FailGrants, now, ct).ConfigureAwait(false);
        var succeeded = plan.Chance is null || DrawMillion() < upgrade.ThresholdPerMillion;
        var convert = succeeded && plan.EquipmentChange is { } change
            ? RecipeEquipmentConversion.Prepare(change, upgrade, piece.Snapshot, change.Tables is null ? 0 : DrawMillion())
            : null;

        // Only the principal is protected. Each additional instance participates in the
        // same preflight, lifecycle and rollback as the other attempt costs.
        var effects = plans.Build(source.ItemId, useRule, costs.Items, succeeded ? [] : failure, [], now, gold: plan.GoldCost)
            .InsertRange(0, secondary.Select(x => (DomainEffect)new DestroyEquipmentEffect(new(x, x.ItemId))));
        var application = await inventory.ApplyAsync(session, effects, now, footprint, ct).ConfigureAwait(false);
        var applied = application.Inventory;
        var consumed = costs.Items;
        foreach (var other in secondary)
        {
            var slot = new BusinessSlot(BusinessInventorySpace.CarriedEquipment, other.SlotIndex);
            consumed = consumed.Add(new(slot, other.ItemId, 1));
            applied = applied with { Cleared = applied.Cleared.Add(slot) };
        }
        if (!succeeded) return Receipt(application with { Inventory = applied }, consumed);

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
        applied = applied with
        {
            Updates = applied.Updates.Add(new(pieceSlot, piece.ItemUid, after)),
            Rewards = applied.Rewards.Add(display),
            Replaced = applied.Replaced.Add(pieceSlot),
        };
        return Receipt(application with { Inventory = applied }, consumed) with { Upgraded = pieceSlot, ItemMaking = growth?.Change };
    }
}
