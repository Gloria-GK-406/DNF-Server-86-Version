using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class TitleChangeDomainService(
    ISelectedSessionDomainService sessions,
    IBusinessInventorySlotDomainService slots,
    TitleReplacementDomainService replacements,
    IMaterialConsumptionDomainService materials,
    ITitleChangeRuleService titleChangeRules,
    TimeProvider clock) : ITitleChangeDomainService
{
    public async ValueTask<TitleChangeResult> UseAsync(SelectedSessionIdentity session, BusinessSlot sourceSlot,
        BusinessSlot targetSlot, IEffectFootprintRecorder footprint, CancellationToken cancellationToken)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        if (!sessions.IsInWorld(session)) return new(TitleChangeRejection.NoSession);
        if (sourceSlot == targetSlot || !IsCarriedStackable(sourceSlot.Space)
            || targetSlot.Space != BusinessInventorySpace.CarriedEquipment)
            return new(TitleChangeRejection.InvalidRequest);

        var sourceBound = slots.Find(session.CharacterId, sourceSlot);
        var targetBound = slots.Find(session.CharacterId, targetSlot);
        if (sourceBound is null || targetBound is null)
            return new(TitleChangeRejection.ItemUnavailable);

        var source = await sourceBound.Container.GetAsync(sourceBound.Slot.Index, cancellationToken).ConfigureAwait(false);
        var target = await targetBound.Container.GetAsync(targetBound.Slot.Index, cancellationToken).ConfigureAwait(false);
        if (source is not { IsPile: true, Count: > 0 }
            || target is not { IsPile: false, Count: 1 }
            || target.Snapshot.Type != ItemTraits.Equipment)
            return new(TitleChangeRejection.ItemUnavailable);

        var now = clock.GetUtcNow();
        if (!TitleReplacementDomainService.MayTakePart(source.Snapshot, now)
            || !TitleReplacementDomainService.MayTakePart(target.Snapshot, now))
            return new(TitleChangeRejection.ItemUnavailable);

        var definition = await titleChangeRules.DefinitionAsync(source.ItemId, cancellationToken).ConfigureAwait(false);
        if (definition is null)
            return new(TitleChangeRejection.UnsupportedContent);

        var outcome = titleChangeRules.Draw(definition, target.ItemId,
            Random.Shared.NextInt64(), Random.Shared.NextInt64());
        if (outcome is null)
            return new(TitleChangeRejection.UnsupportedContent);

        // Pre-validate placement and lifecycle before any debit so unsupported content never consumes the source item.
        var placement = await replacements.PlacementInSlotAsync(outcome.ResultItemId, targetSlot, cancellationToken)
            .ConfigureAwait(false);
        if (placement is null || !TitleReplacementDomainService.KeepsPiece(target.Snapshot, placement))
            return new(TitleChangeRejection.UnsupportedContent);
        var prepared = await replacements.PrepareAsync(
            TitleReplacementDomainService.Replace(target.Snapshot, outcome.ResultItemId), cancellationToken).ConfigureAwait(false);
        if (prepared is null) return new(TitleChangeRejection.UnsupportedContent);

        // Every refusal happens before this debit. From here a failure throws, so the command's work unit
        // rolls back the debit and the in-place title transition together.
        var debit = await materials.ConsumeAsync(session, [new MaterialCost(sourceSlot, source.ItemId, 1)], cancellationToken)
            .ConfigureAwait(false);
        if (!debit.Success) return new(TitleChangeRejection.ItemUnavailable);

        var updated = await targetBound.Container.UpdateAsync(target, _ => prepared, cancellationToken)
            .ConfigureAwait(false);
        var remaining = (await sourceBound.Container.GetAsync(sourceSlot.Index, cancellationToken).ConfigureAwait(false))?.Snapshot;
        return new(TitleChangeRejection.None,
            new(session, sourceSlot, targetSlot, source.ItemId, target.ItemId, outcome.ResultItemId,
                outcome.IsSuccessBranch, remaining, updated.Snapshot, [sourceSlot, targetSlot], clock.GetUtcNow()));
    }

    private static bool IsCarriedStackable(BusinessInventorySpace space) => space is
        BusinessInventorySpace.Consumable or BusinessInventorySpace.Material
        or BusinessInventorySpace.Quest or BusinessInventorySpace.ExpertMaterial;
}
