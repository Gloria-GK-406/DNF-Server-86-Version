using System.Collections.Immutable;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Inventory;

namespace Dfo.Server.Infrastructure.Content;

internal sealed partial class PvfRecipeContentSource
{
    private readonly Dictionary<bool, RecipeAdjustmentTables?> adjustmentTables = [];

    private RecipePlan? ChangeEquipment(PvfArchive archive, RecipeFields fields, int primary,
        int pieceCount, int product, ItemMakingRequirement? making, RecipePlan plan)
    {
        var inherit = fields.Has(MaintainAbilityField);
        var secondMarker = fields.Has("[use 2nd upgrade table]");
        var second = secondMarker || fields.Category == "use 2nd upgrade table";
        var tableNumber = fields.Number("[recipe adjustment table]");
        var custom = fields.Has("[custom upgrade type]");
        var removeForging = fields.Number("[recipe remove forging]");
        var removeEnchant = fields.Number("[recipe remove enchant]");
        if (fields.Category is not (null or "use 2nd upgrade table")
            || secondMarker && fields.Values("[use 2nd upgrade table]") is not []
            || second && tableNumber == 1
            || custom && (second || tableNumber.HasValue)
            || inherit && (fields.Text(MaintainAbilityField) != "normal" || second || custom || tableNumber.HasValue))
            return null;

        RecipeAdjustmentTables? tables = null;
        var legacyForgeLoss = false;
        if (custom)
        {
            if (fields.Text("[custom upgrade type]") is not { Length: > 0 } name
                || (tables = ReadNamedAdjustment(archive, name)) is null) return null;
        }
        else if (!inherit)
        {
            // [item category] also marks chance drawings with no probability declaration.
            // Do not infer a deterministic upgrade just from that category or from an input slot.
            if (tableNumber is null)
            {
                if (pieceCount != 1 || plan.Chance is not null) return null;
                if (LegacyAdjustments.Find(primary, product) is { } legacy)
                {
                    if (legacy.Second != second) return null;
                    legacyForgeLoss = legacy.RemoveForging;
                }
                // The old 2/5 scripts share a plain conversion default. Do not apply it to
                // unresolved event/expiry conversions or infer missing second-table odds.
                else if (second || (fields.Suffix is not (2 or 5) && !fields.Has("[recipe mode]")))
                    return null;
            }
            else second = tableNumber == 2;
            if (!adjustmentTables.TryGetValue(second, out tables))
                adjustmentTables[second] = tables = ReadAdjustmentTables(archive, second);
            if (tables is null) return null;
        }
        // The native Requiem contract reseals its result and explicitly returns the source
        // on failure. Extended transformations select their own attribute policy instead.
        var declaredPrimary = fields.Number("[recipe primary item]");
        if (fields.Suffix == 1 && inherit && making is null && removeEnchant is null && removeForging is null
            && declaredPrimary is null && plan.Chance is { SuccessPerMillion: null } chance
            && chance.FailOutputs.Any(x => x.ItemId == primary) && LegacyReseals.Contains((primary, product)))
            return plan;

        var change = new RecipeEquipmentChange(tables, removeForging == 1 || removeForging is null && legacyForgeLoss,
            making?.Category, making?.Level ?? 0)
        {
            RemovesEnchanting = removeEnchant == 1 || removeEnchant is null && tables is not null,
            PrimaryItemId = declaredPrimary
        };
        return plan with { EquipmentChange = change };
    }

    private static RecipeAdjustmentTables? ReadAdjustmentTables(PvfArchive archive, bool second)
    {
        var parameters = PvfDocument.TryOpen(archive, "etc/serverparameter.etc", PvfPreamble.Ignore);
        var reinforcement = Weights(second ? "[recipe upgrade table 2nd]" : "[recipe upgrade table]");
        var amplification = Weights(second ? "[recipe amplify table 2nd]" : "[recipe amplify table]");
        return reinforcement.IsDefaultOrEmpty || amplification.IsDefaultOrEmpty ? null : new(second, reinforcement, amplification);

        ImmutableArray<int> Weights(string name)
        {
            if (parameters?.Sections.Where(s => s.Name == name).ToArray() is not [{ Values: { Count: 1056 } data }]
                || data.Any(t => t.Kind != PvfTokenKind.Int32 || t.Value < 0)) return [];
            var weights = ImmutableArray.CreateBuilder<int>(32 * 32);
            for (var level = 0; level < 32; level++)
            {
                if (data[level * 33].Value != level) return [];
                long sum = 0;
                for (var target = 0; target < 32; target++)
                {
                    var weight = data[level * 33 + 1 + target].Value;
                    sum += weight;
                    weights.Add(weight);
                }
                if (sum != (level == 31 ? 0 : 1_000_000)) return [];
            }
            return weights.MoveToImmutable();
        }
    }
}
