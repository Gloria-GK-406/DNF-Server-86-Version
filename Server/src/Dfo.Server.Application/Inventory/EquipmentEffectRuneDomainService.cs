using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class EquipmentEffectRuneDomainService(
    ISelectedSessionDomainService sessions,
    ICharacterActivityAdmission activityAdmission,
    IBusinessInventorySlotDomainService slots,
    IEquipmentDomainService equipments,
    IEquipmentEffectRuneRuleService rules,
    IItemLifecycleDomainService lifecycle,
    TimeProvider clock) : IEquipmentEffectRuneDomainService
{
    public async ValueTask<EquipmentEffectRuneResult> ApplyAsync(
        SelectedSessionIdentity session,
        BusinessSlot runeSlot,
        BusinessSlot targetSlot,
        IEffectFootprintRecorder footprint,
        CancellationToken cancellationToken)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        if (!sessions.IsInWorld(session))
            return new(EquipmentEffectRuneRejection.NoSession);
        if (activityAdmission.Conflict(ActivityAdmission.TownItemAction, session) is not null)
            return new(EquipmentEffectRuneRejection.NotInTown);
        if (runeSlot == targetSlot
            || !runeSlot.Space.IsCarriedItemSpace()
            || runeSlot.Space == BusinessInventorySpace.TowerQuickSlot
            || targetSlot.Space != BusinessInventorySpace.CarriedEquipment)
            return new(EquipmentEffectRuneRejection.InvalidRequest);

        var runeBound = slots.Find(session.CharacterId, runeSlot);
        var targetBound = slots.Find(session.CharacterId, targetSlot);
        if (runeBound is null)
            return new(EquipmentEffectRuneRejection.RuneUnavailable);
        if (targetBound is null)
            return new(EquipmentEffectRuneRejection.TargetUnavailable);

        var rune = await runeBound.Container.GetAsync(runeBound.Slot.Index, cancellationToken).ConfigureAwait(false);
        if (rune is null)
            return new(EquipmentEffectRuneRejection.RuneUnavailable);

        var targetItem = await targetBound.Container.GetAsync(targetBound.Slot.Index, cancellationToken).ConfigureAwait(false);
        if (targetItem is null)
            return new(EquipmentEffectRuneRejection.TargetUnavailable);

        var targetInstance = await equipments.Of(session.CharacterId).FindAtAsync(targetSlot, cancellationToken).ConfigureAwait(false);
        if (targetInstance is null)
            return new(EquipmentEffectRuneRejection.NotEquipment);

        var target = await targetInstance.ReadAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var decision = await rules.EvaluateAsync(rune.Snapshot, target.Snapshot, now, cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed)
            return new(decision.Rejection);

        // Every refusal returns before this debit. A storage failure after this point throws
        // and the command's work unit rolls back both the rune debit and the weapon update.
        _ = await ItemContainerOperations.ConsumeAsync(runeBound.Container, rune, 1, lifecycle, cancellationToken)
            .ConfigureAwait(false);
        var updated = await targetInstance.SetRuneAsync(decision.NextEffectId!.Value, cancellationToken)
            .ConfigureAwait(false);

        return new(EquipmentEffectRuneRejection.None,
            new(session, runeSlot, rune.ItemId, targetSlot, updated.Snapshot, decision.NextEffectId.Value, now));
    }
}
