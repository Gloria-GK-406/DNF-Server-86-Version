using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal static class RecipeEquipmentConversion
{
    public static RecipeEquipmentUpgrade Resolve(int source, EquipmentDefinition from,
        int output, EquipmentDefinition to)
    {
        // Old free equipment can become sealable. This does not grant a new seal.
        var supported = (from.AttachType, to.AttachType) is
            ("trade" or "sealing", "trade" or "sealing") or ("free", "sealing");
        if (!supported || from.EquipmentType != to.EquipmentType || from.IsGrowthEquipment || to.IsGrowthEquipment)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Unsupported equipment conversion.");
        return new(source, output, to.AttachType == "sealing", to.MaxDurability, from.MaxDurability, 10000, []);
    }

    internal static void ValidateState(ItemSnapshot piece)
    {
        if (piece.AmplifyType > 4 || (piece.AmplifyType == 0) != (piece.AmplifyValue == 0)
            || piece.SealFlag > 1
            || piece.EquipmentUnlockAt is not null)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Unresolved equipment state.");
        // There is no rule for transferring or discarding rolled magic options on a template change.
        if (piece.RandomOption0 is not (0, 0, 0) || piece.RandomOption1 is not (0, 0, 0)
            || piece.RandomOption2 is not (0, 0, 0) || piece.RandomOptionChange is not (0, 0, 0)
            || piece.RandomOptionState != 0 || piece.RandomOptionChangeState != 0
            || piece.RandomOptionChangedIndex != byte.MaxValue)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Unresolved magic seal options.");
    }

    public static void Validate(RecipeEquipmentChange change, RecipeEquipmentUpgrade upgrade, ItemSnapshot piece)
    {
        ValidateState(piece);
        if (!upgrade.OutputSealed && (piece.SealFlag != 0 || piece.ResealCount != 0))
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Output cannot retain sealing history.");
        if (change.Tables is not { } tables) return;
        if (piece.GenuineUpgrade != 0 && !change.RemovesForging)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "No forging rule for this drawing.");
        var weights = piece.AmplifyType == 0 ? tables.Reinforcement : tables.Amplification;
        if (weights.IsDefaultOrEmpty || weights.Length != 32 * 32)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Missing recipe adjustment table.");
        long total = 0;
        foreach (var weight in weights.AsSpan(piece.ReinforcementLevel * 32, 32))
        {
            if (weight < 0)
                throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Negative recipe adjustment weight.");
            total += weight;
        }
        if (total != 1_000_000)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid recipe adjustment row.");
    }

    public static Func<ItemSnapshot, ItemSnapshot> Prepare(RecipeEquipmentChange change, RecipeEquipmentUpgrade upgrade,
        ItemSnapshot piece, int roll)
    {
        var level = piece.ReinforcementLevel;
        if (change.Tables is { } tables)
        {
            var weights = piece.AmplifyType == 0 ? tables.Reinforcement : tables.Amplification;
            level = Draw(weights.AsSpan(level * 32, 32), roll);
        }
        return next => next with
        {
            Attribute = (byte)((piece.Attribute & 0xE0) | level),
            Durability = upgrade.OutputMaxDurability ?? piece.Durability,
            EnchantCardId = change.RemovesEnchanting ? 0 : next.EnchantCardId,
            EnchantUpgradeCount = change.RemovesEnchanting ? (byte)0 : next.EnchantUpgradeCount,
            GenuineUpgrade = change.RemovesForging ? (byte)0 : next.GenuineUpgrade,
        };
    }

    private static byte Draw(ReadOnlySpan<int> row, int roll)
    {
        for (byte level = 0; level < row.Length; level++)
        {
            roll -= row[level];
            if (roll < 0) return level;
        }
        throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid recipe adjustment roll.");
    }
}
