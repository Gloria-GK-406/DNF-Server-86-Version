using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal static class RecipeEquipmentConversion
{
    public static RecipeEquipmentUpgrade Resolve(RecipeEquipmentChange change, int source, EquipmentDefinition from,
        int output, EquipmentDefinition to)
    {
        if (from.EquipmentType != to.EquipmentType || from.IsGrowthEquipment || to.IsGrowthEquipment
            || from.AttachType is not ("trade" or "sealing") || to.AttachType is not ("trade" or "sealing")
            || change.Tables is null && (change.RemovesForging || from.AttachType != "trade" || to.AttachType != "trade"))
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Unsupported equipment conversion.");
        return new(source, output, to.AttachType == "sealing", to.MaxDurability, from.MaxDurability, 10000, []);
    }

    public static Func<ItemSnapshot, ItemSnapshot> Prepare(RecipeEquipmentChange change, RecipeEquipmentUpgrade upgrade,
        ItemSnapshot piece, int roll)
    {
        if (piece.AmplifyType > 4 || (piece.AmplifyType == 0) != (piece.AmplifyValue == 0)
            || piece.SealFlag > 1 || !upgrade.OutputSealed && (piece.SealFlag != 0 || piece.ResealCount != 0)
            || piece.EquipmentUnlockAt is not null)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Unresolved equipment state.");
        // There is no rule for transferring or discarding rolled magic options on a template change.
        if (piece.RandomOption0 is not (0, 0, 0) || piece.RandomOption1 is not (0, 0, 0)
            || piece.RandomOption2 is not (0, 0, 0) || piece.RandomOptionChange is not (0, 0, 0)
            || piece.RandomOptionState != 0 || piece.RandomOptionChangeState != 0
            || piece.RandomOptionChangedIndex != byte.MaxValue)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Unresolved magic seal options.");
        var durability = upgrade.OutputMaxDurability ?? piece.Durability;
        if (change.Tables is not { } tables) return next => next with { Durability = durability };

        if (piece.GenuineUpgrade != 0 && !change.RemovesForging)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "No forging rule for this drawing.");
        var weights = piece.AmplifyType == 0 ? tables.Reinforcement : tables.Amplification;
        if (weights.Length != 32 * 32 || roll is < 0 or >= 10000)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid recipe adjustment.");
        // The PVF row is indexed by the low five bits even for amplified pieces. AmplifyValue is the stat.
        var remaining = roll * 100;
        for (var level = 0; level < 32; level++)
        {
            remaining -= weights[piece.ReinforcementLevel * 32 + level];
            if (remaining >= 0) continue;
            var attribute = (byte)((piece.Attribute & 0xE0) | level);
            return next => next with
            {
                Durability = durability,
                Attribute = attribute,
                EnchantCardId = 0,
                EnchantUpgradeCount = 0,
                GenuineUpgrade = 0,
            };
        }
        // Level 31 has no distribution. Never turn a missing outcome into a downgrade to zero.
        throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Empty recipe adjustment row.");
    }
}
