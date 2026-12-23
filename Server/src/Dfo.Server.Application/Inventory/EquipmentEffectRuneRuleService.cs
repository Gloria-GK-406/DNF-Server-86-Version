using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed class EquipmentEffectRuneRuleService(
    IEquipmentEffectRuneDefinitionSource runes,
    IEquipmentDefinitionSource equipments) : IEquipmentEffectRuneRuleService
{
    private const int MinimumRarity = 2; // Rare or above; Common (0) and Uncommon (1) are rejected by A21 and PVF.

    public async ValueTask<EquipmentEffectRuneDecision> EvaluateAsync(
        ItemSnapshot rune,
        ItemSnapshot target,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rune);
        ArgumentNullException.ThrowIfNull(target);

        if (!rune.IsPile || rune.Count <= 0 || rune.Lifetime.IsExpired(now))
            return new(EquipmentEffectRuneRejection.RuneUnavailable);
        if (rune.EquipmentLockId != 0 || rune.SortLockFlag != 0)
            return new(EquipmentEffectRuneRejection.Locked);

        var runeDefinition = await runes.FindAsync(rune.ItemId, cancellationToken).ConfigureAwait(false);
        if (runeDefinition is null)
            return new(EquipmentEffectRuneRejection.RuneUnavailable);

        if (target.IsPile || target.Count != 1 || !target.Type.HasFlag(ItemTraits.Equipment))
            return new(EquipmentEffectRuneRejection.NotEquipment);
        if (target.IsMirror || target.Lifetime.IsExpired(now))
            return new(EquipmentEffectRuneRejection.TargetUnavailable);
        if (target.EquipmentLockId != 0 || target.SortLockFlag != 0)
            return new(EquipmentEffectRuneRejection.Locked);
        if (target.SealFlag != 0)
            return new(EquipmentEffectRuneRejection.SealedTarget);

        var equipment = await equipments.GetEquipmentAsync(target.ItemId, cancellationToken).ConfigureAwait(false);
        if (equipment is null)
            return new(EquipmentEffectRuneRejection.NotEquipment);
        if (!string.Equals(equipment.EquipmentType, "weapon", StringComparison.Ordinal))
            return new(EquipmentEffectRuneRejection.InvalidTarget);
        if (equipment.Rarity < MinimumRarity)
            return new(EquipmentEffectRuneRejection.InvalidTarget);
        // A21 UI (0x012666E8) rejects attach type 5 ([account]).
        if (string.Equals(equipment.AttachType, "account", StringComparison.OrdinalIgnoreCase))
            return new(EquipmentEffectRuneRejection.InvalidTarget);

        if (runeDefinition.IsRemoval)
        {
            return target.Rune == 0
                ? new(EquipmentEffectRuneRejection.NoEffectToRemove)
                : new(EquipmentEffectRuneRejection.None, (ushort)0);
        }

        if (target.Rune == runeDefinition.EffectId)
            return new(EquipmentEffectRuneRejection.SameEffect);

        return new(EquipmentEffectRuneRejection.None, runeDefinition.EffectId);
    }
}
