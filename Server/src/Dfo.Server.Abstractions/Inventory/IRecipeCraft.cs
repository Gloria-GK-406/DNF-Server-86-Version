using Dfo.Server.Abstractions.Effects;
using System.Collections.Immutable;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Inventory;

public sealed record RecipeAmount(int ItemId, int Count);
public sealed record ItemMakingRequirement(string Category, int Level)
{
    /// <summary>Whether this equipment template participates in the drawing's reinforcement roll.</summary>
    public bool RollReinforcement { get; init; }
}

public sealed record RecipePlan(ImmutableArray<RecipeAmount> Required, ImmutableArray<RecipeAmount> Produced)
{
    /// <summary>Carried gold per attempt. Never a physical item or eligible for material savings.</summary>
    public int GoldCost { get; init; }

    /// <summary>Category and difficulty declared by a new-equipment drawing, independent of character level.</summary>
    public ItemMakingRequirement? ItemMaking { get; init; }

    /// <summary>Probabilistic recipes (<c>[success rate]</c>). Null for deterministic recipes.</summary>
    public RecipeChance? Chance { get; init; }
    public RecipeEquipmentChange? EquipmentChange { get; init; }

    /// <summary><c>[broadcast type]</c> is set: a successful craft is told to the whole server.</summary>
    public bool Broadcast { get; init; }

    /// <summary>The PVF declares materials on the product and no separate drawing debit.</summary>
    public bool MaterialsOnly { get; init; }
    public bool SingleAttempt { get; init; }
    public int DisjointerLevel { get; init; }
}
/// <param name="SuccessPerTenThousand"><c>[success rate]</c>, read as parts per ten thousand (user decision 2026-11-07).</param>
/// <param name="FailOutputs"><c>[fail output]</c>: what a failed attempt yields instead of the products.</param>
/// <param name="MaintainAbility"><c>[maintain ability] normal</c>: an equipment input passes its upgrades to the product.</param>
public sealed record RecipeChance(int SuccessPerTenThousand, ImmutableArray<RecipeAmount> FailOutputs, bool MaintainAbility)
{
    /// <summary>A named recipe may use millionths. Native success rate uses ten-thousandths.</summary>
    public int? SuccessPerMillion { get; init; }
    public int ThresholdPerMillion => SuccessPerMillion ?? checked(SuccessPerTenThousand * 100);
}

/// <summary>Equipment conversion applied on success. Null tables mean [maintain ability] normal.</summary>
public sealed record RecipeEquipmentChange(RecipeAdjustmentTables? Tables, bool RemovesForging,
    string? MakingCategory, int MakingLevel)
{
    public bool RemovesEnchanting { get; init; }
    public int? PrimaryItemId { get; init; }
}

/// <summary>32 rows indexed by the original upgrade level, each with 32 output weights per million.</summary>
public sealed record RecipeAdjustmentTables(bool Second, ImmutableArray<int> Reinforcement, ImmutableArray<int> Amplification);

/// <summary>One equipment input changes template in place on success and stays untouched on failure.</summary>
/// <param name="FailGrants">The fail outputs other than the returned piece.</param>
public sealed record RecipeEquipmentUpgrade(int SourceItemId, int OutputItemId, bool OutputSealed, ushort? OutputMaxDurability,
    ushort? SourceMaxDurability, int SuccessPerTenThousand, ImmutableArray<RecipeAmount> FailGrants)
{
    public RecipeEquipmentChange? Change { get; init; }
    public ImmutableArray<RecipeAmount> Sacrifices { get; init; } = [];
    /// <summary>A named recipe may use millionths. Native success rate uses ten-thousandths.</summary>
    public int? SuccessPerMillion { get; init; }
    public int ThresholdPerMillion => SuccessPerMillion ?? checked(SuccessPerTenThousand * 100);
}

/// <summary>Draws a value in 0..9999 for one probabilistic recipe attempt.</summary>
public interface IRecipeChanceRollSource
{
    int Next();
    int NextMillion() => checked(Next() * 100);
}
public interface IRecipeContentSource
{
    ValueTask<RecipePlan?> GetAsync(int drawingId, CancellationToken cancellationToken);
    string? ExplainRejection(int drawingId) => null;
    ValueTask<RecipePlan?> GetByProductAsync(int productId, CancellationToken ct) => GetAsync(productId, ct);
}
/// <summary>Only a successful table-based conversion needs a second independent roll.</summary>
public enum RecipeUpgradeOutcome { Failed, Success, SuccessWithAdjustment }

/// <summary>Resolves drawings and decides conversions without reading or writing player assets.</summary>
public interface IRecipeCraftRuleService
{
    ValueTask<RecipePlan> GetResultAsync(int drawingId, CancellationToken cancellationToken);
    ValueTask<RecipePlan> GetByProductAsync(int productId, CancellationToken ct) => GetResultAsync(productId, ct);
    bool Succeeds(RecipeChance chance, int roll);
    /// <summary>Resolves the unique equipment pair and checks the template constraints of this upgrade.</summary>
    ValueTask<RecipeEquipmentUpgrade> EquipmentUpgradeAsync(RecipePlan plan, CancellationToken cancellationToken);
    /// <summary>Reject invalid equipment before drawing any random values or charging costs.</summary>
    void ValidateUpgradeInput(RecipeEquipmentUpgrade upgrade, ItemSnapshot piece);
    void ValidateSacrifice(ItemSnapshot piece);
    RecipeUpgradeOutcome DecideUpgrade(RecipeEquipmentUpgrade upgrade, int successRoll);
    /// <summary>Prepares the in-place rewrite for a successful attempt, before any inventory mutation.</summary>
    Func<ItemSnapshot, ItemSnapshot> PrepareUpgrade(RecipeEquipmentUpgrade upgrade, ItemSnapshot piece, int adjustmentRoll);
}
public sealed record RecipeCraftReceipt(OpeningInventoryReceipt Inventory,
    ImmutableArray<OpeningSlotConsumption> Consumed)
{
    public ItemMakingChange? ItemMaking { get; init; }
    public int? GoldAfter { get; init; }
    public int MaterialsSaved { get; init; }
    /// <summary>The equipment piece a successful upgrade recipe converted in place; its product row is display-only.</summary>
    public BusinessSlot? Upgraded { get; init; }
}
public interface IRecipeCraftDomainService
{
    ValueTask<RecipeCraftReceipt> RefreshAsync(RecipeCraftReceipt receipt, CancellationToken cancellationToken);
    ValueTask<RecipeCraftReceipt> CraftAsync(SelectedSessionIdentity session, BusinessSlot drawing,
        int quantity, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken cancellationToken);
    ValueTask<RecipeCraftReceipt> CraftByProductAsync(SelectedSessionIdentity session, int productId,
        int quantity, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken cancellationToken);
}
