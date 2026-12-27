using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed class RecipeCraftRuleService(IRecipeContentSource content, IEquipmentDefinitionSource equipment) : IRecipeCraftRuleService
{
    public async ValueTask<RecipePlan> GetResultAsync(int drawingId, CancellationToken ct) =>
        Validate(await content.GetAsync(drawingId, ct).ConfigureAwait(false)
        ?? throw Unsupported(content.ExplainRejection(drawingId) ?? "Unsupported drawing."));

    public async ValueTask<RecipePlan> GetByProductAsync(int productId, CancellationToken ct) =>
        Validate(await content.GetByProductAsync(productId, ct).ConfigureAwait(false)
        ?? throw Unsupported("Unknown material compound product."));

    private static RecipePlan Validate(RecipePlan plan)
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
        return plan;
    }

    public bool Succeeds(RecipeChance chance, int roll) => roll < chance.ThresholdPerMillion;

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
            Change = change,
            SuccessPerTenThousand = chance?.SuccessPerTenThousand ?? 10000,
            SuccessPerMillion = chance?.SuccessPerMillion,
            FailGrants = fail.Where(x => x.ItemId != primary).ToImmutableArray(),
            Sacrifices = pieces.Keys.Select(id => new RecipeAmount(id, 1)).ToImmutableArray()
        };
    }

    /// <remarks>A21 refuses both locally before sending (compound pre-check); the server codes are 0x13 and 0xD9.</remarks>
    public void ValidateUpgradeInput(RecipeEquipmentUpgrade upgrade, ItemSnapshot piece)
    {
        if (EquipmentAmplification.IsUnpurified(piece))
            throw new OpeningRejectedException(OpeningRejection.EquipmentUnpurified, "Unpurified equipment input.");
        if (upgrade.SourceMaxDurability is { } full && piece.Durability < full)
            throw new OpeningRejectedException(OpeningRejection.EquipmentUnrepaired, "Unrepaired equipment input.");
        if (upgrade.Change is { } change)
            RecipeEquipmentConversion.Validate(change, upgrade, piece);
    }

    public void ValidateSacrifice(ItemSnapshot piece)
    {
        if (EquipmentAmplification.IsUnpurified(piece))
            throw new OpeningRejectedException(OpeningRejection.EquipmentUnpurified, "Unpurified secondary equipment.");
        RecipeEquipmentConversion.ValidateState(piece);
    }

    public RecipeUpgradeOutcome DecideUpgrade(RecipeEquipmentUpgrade upgrade, int successRoll)
    {
        if (successRoll >= upgrade.ThresholdPerMillion) return RecipeUpgradeOutcome.Failed;
        return upgrade.Change?.Tables is null ? RecipeUpgradeOutcome.Success : RecipeUpgradeOutcome.SuccessWithAdjustment;
    }

    public Func<ItemSnapshot, ItemSnapshot> PrepareUpgrade(RecipeEquipmentUpgrade upgrade, ItemSnapshot piece, int adjustmentRoll)
    {
        if (upgrade.Change is { } change)
            return RecipeEquipmentConversion.Prepare(change, upgrade, piece, adjustmentRoll);

        // Only the probabilistic requiem drawing explicitly promises a newly sealed product.
        return transformed => transformed with
        {
            SealFlag = upgrade.OutputSealed ? (byte)1 : transformed.SealFlag,
            Durability = upgrade.OutputMaxDurability ?? transformed.Durability,
        };
    }

    private static OpeningRejectedException Unsupported(string detail) => new(OpeningRejection.UnsupportedContent, detail);
}
