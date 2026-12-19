using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.OnlineUsers;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class EquipmentEnchantDomainService(
    ISelectedSessionDomainService sessions,
    IBusinessInventorySlotDomainService slots,
    IEquipmentDomainService equipments,
    IEquipmentEffectPlanRuleService rules,
    IApplyEffectsDomainService effects,
    IInventoryEffectPreflightDomainService preflight,
    IMaterialConsumptionDomainService materials,
    TimeProvider clock) : IEquipmentEnchantDomainService
{
    public async ValueTask<EquipmentEnchantResult> EnchantAsync(
        SelectedSessionIdentity session, BusinessSlot beadSlot, BusinessSlot targetSlot,
        IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        if (!sessions.IsInWorld(session))
            return new(EquipmentEnchantRejection.NoSession);

        if (!beadSlot.Space.IsCarriedItemSpace()
            || !(targetSlot.Space == BusinessInventorySpace.CarriedEquipment
                || targetSlot.Space.IsWornEquipmentSpace()
                || targetSlot.Space == BusinessInventorySpace.CreatureEquipment)
            || beadSlot == targetSlot)
            return new(EquipmentEnchantRejection.InvalidRequest);

        BoundInventorySlot? beadBound;
        BoundInventorySlot? targetBound;
        try
        {
            beadBound = slots.Find(session.CharacterId, beadSlot);
            targetBound = slots.Find(session.CharacterId, targetSlot);
        }
        catch (InventorySlotMappingException)
        {
            return new(EquipmentEnchantRejection.InvalidRequest);
        }
        if (beadBound is null || targetBound is null)
            return new(EquipmentEnchantRejection.ItemUnavailable);
        var bead = await beadBound.Container.GetAsync(beadBound.Slot.Index, ct)
            .ConfigureAwait(false);
        var target = targetSlot.Space == BusinessInventorySpace.CreatureEquipment
            ? await targetBound.Container.GetAsync(targetBound.Slot.Index, ct).ConfigureAwait(false)
            : await equipments.Of(session.CharacterId).FindAtAsync(targetSlot, ct).ConfigureAwait(false) is { } instance
                ? await instance.ReadAsync(ct).ConfigureAwait(false) : null;
        if (target is null)
            return new(EquipmentEnchantRejection.ItemUnavailable);
        if (target.Snapshot.Lifetime.IsExpired(clock.GetUtcNow()))
            return new(EquipmentEnchantRejection.ItemUnavailable);
        if (target.Snapshot.EquipmentLockId != 0 || target.Snapshot.SortLockFlag != 0)
            return new(EquipmentEnchantRejection.Locked);
        if (bead is not { IsPile: true, Count: > 0 })
            return new(EquipmentEnchantRejection.MaterialUnavailable);
        if (bead.Snapshot.EquipmentLockId != 0 || bead.Snapshot.SortLockFlag != 0
            || bead.Snapshot.Lifetime.IsExpired(clock.GetUtcNow()))
            return new(EquipmentEnchantRejection.MaterialUnavailable);
        var plan = await rules.EnchantAsync(target, beadSlot, bead.Snapshot, ct).ConfigureAwait(false);
        var cardId = plan.Decision;
        if (cardId is null) return new(EquipmentEnchantRejection.UnsupportedContent);

        if (targetSlot.Space == BusinessInventorySpace.CreatureEquipment)
        {
            // Pet equipment is a detached ItemReference rather than an IEquipmentInstance, so the
            // equipment effect handlers cannot address it. Settle the same rule directly: debit the
            // bead, then write the resolved card into the pet equipment's core.
            var consumed = await materials.ConsumeAsync(session, [new(beadSlot, bead.ItemId, 1)], ct).ConfigureAwait(false);
            if (!consumed.Success) return new(EquipmentEnchantRejection.MaterialUnavailable);
            var enchant = plan.Effects.OfType<SetEquipmentEnchantmentEffect>().Single();
            var changed = target.Snapshot with
            {
                EnchantCardId = cardId.Value,
                EnchantUpgradeCount = enchant.UpgradeCount ?? target.Snapshot.EnchantUpgradeCount,
            };
            await targetBound.Container.UpdateAsync(target, _ => changed, ct).ConfigureAwait(false);
            var remaining = (await beadBound.Container.GetAsync(beadSlot.Index, ct).ConfigureAwait(false))?.Snapshot;
            return new(EquipmentEnchantRejection.None,
                new(session, beadSlot, targetSlot, cardId.Value, changed, remaining, clock.GetUtcNow()));
        }

        var context = new EffectExecutionContext(session.AccountId, session.CharacterId, clock.GetUtcNow(), footprint, session);
        if ((await preflight.PreviewAsync(context, plan.Effects, ct).ConfigureAwait(false)).Rejection != InventoryEffectRejection.None)
            return new(EquipmentEnchantRejection.MaterialUnavailable);
        var applied = await effects.ApplyAsync(context, plan.Effects, ct).ConfigureAwait(false);
        var appliedChange = applied.Changes<EquipmentEffectChange>().Single().After!;
        var remainingAfter = (await beadBound.Container.GetAsync(beadSlot.Index, ct).ConfigureAwait(false))?.Snapshot;
        return new(EquipmentEnchantRejection.None,
            new(session, beadSlot, targetSlot, cardId.Value, appliedChange,
                remainingAfter, context.At));
    }
}
