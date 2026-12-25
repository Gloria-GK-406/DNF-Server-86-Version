using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

/// <summary>
/// The constraints every ticket that turns a carried title into another title in its own slot shares: which
/// pieces may take part, whether the result fits the original slot, and what the piece keeps.
/// </summary>
/// <remarks>
/// Targets, draws, costs and replies stay with each ticket, and so does the write: callers debit between the
/// preparation here and the container update. <see cref="IEquipmentInstance.TransformAsync"/> is a different
/// transition. It refuses the original template and clears the weapon effect rune, while a limited cube may
/// draw the original title back.
/// </remarks>
internal sealed class TitleReplacementDomainService(
    IItemPlacementRuleService placements,
    IItemSlotRuleService slotRules,
    IItemLifecycleDomainService lifecycle)
{
    /// <summary>Neither the ticket nor its target may be locked or expired.</summary>
    public static bool MayTakePart(ItemSnapshot item, DateTimeOffset now) =>
        item.EquipmentLockId == 0 && item.SortLockFlag == 0 && !item.Lifetime.IsExpired(now);

    /// <summary>The drawn template's placement, or null when it is undeclared or cannot sit in the target's slot.</summary>
    public async ValueTask<ItemPlacement?> PlacementInSlotAsync(int resultItemId, BusinessSlot targetSlot,
        CancellationToken cancellationToken)
    {
        var placement = await placements.PlacementForAsync(resultItemId, cancellationToken).ConfigureAwait(false);
        var destination = await placements.PlacementForAsync(resultItemId, targetSlot.Space, cancellationToken)
            .ConfigureAwait(false);
        return destination is not null && slotRules.CanOccupySlot(targetSlot, destination) ? placement : null;
    }

    /// <summary>Whether the result is the same sort of equipment, so the target can stay the same piece.</summary>
    public static bool KeepsPiece(ItemSnapshot target, ItemPlacement result) =>
        !target.IsPile && target.Type == ItemTraits.Equipment
        && result.WorldClass == ItemWorldClass.Equipment
        && result.Traits == target.Type && result.ItemKind == target.LegacyKind;

    /// <summary>
    /// The same piece under the drawn template. Everything not named here is retained, including the item's
    /// identity, instance value, bead, seal and trade state; this is the only place that decides it.
    /// </summary>
    public static ItemSnapshot Replace(ItemSnapshot target, int resultItemId) =>
        target with { ItemId = resultItemId, AvatarDetail = null, CreatureDetail = null };

    /// <summary>The replacement checked against its template before any debit, or null when content refuses it.</summary>
    public async ValueTask<ItemSnapshot?> PrepareAsync(ItemSnapshot replacement, CancellationToken cancellationToken)
    {
        try { return await lifecycle.PrepareNewAsync(replacement, cancellationToken).ConfigureAwait(false); }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }
}
