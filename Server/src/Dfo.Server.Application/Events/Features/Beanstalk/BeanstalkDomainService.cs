using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Events;

internal sealed class BeanstalkDomainService(IEventPersistence events, IEventPeriodRuleService periods,
    IBeanstalkPersistence state, ISelectedSessionDomainService sessions,
    IOnlineCharacterRuntimeDomainService online, IEntryPlacementRuleService placement,
    ICharacterActivityAdmission admission, IMaterialConsumptionDomainService materials,
    IBusinessInventorySlotDomainService slots, ActivityItemUse use, IApplyEffectsDomainService effects,
    IItemDeliveryDomainService delivery, BeanstalkRuleService rules, TimeProvider clock) : IBeanstalkDomainService
{
    internal async ValueTask<EventConfiguration?> ActiveAsync(DateTimeOffset at, CancellationToken ct)
    {
        var configuration = await events.ConfigurationAsync(BeanstalkEvent.Definition.EventId, ct).ConfigureAwait(false);
        return configuration is not null && periods.IsActive(configuration, at) && rules.HasItems ? configuration : null;
    }

    public async ValueTask<int?> ReadStageAsync(CharacterId character, DateTimeOffset at, CancellationToken ct) =>
        await ActiveAsync(at, ct).ConfigureAwait(false) is { } active
            ? await state.ReadStageAsync(active.SeasonId, character, ct).ConfigureAwait(false) : null;

    public async ValueTask<bool> CanAccessShopAsync(SelectedSessionIdentity session, int npcId, CancellationToken ct) =>
        !rules.OwnsShop(npcId) || await InSeriaRoomAsync(session, standing: true, ct).ConfigureAwait(false)
        && await ActiveAsync(clock.GetUtcNow(), ct).ConfigureAwait(false) is not null;

    internal async ValueTask<bool> InSeriaRoomAsync(SelectedSessionIdentity session, bool standing, CancellationToken ct) =>
        sessions.IsInWorld(session)
        && (!standing || online.StandingOf(session) is not null)
        && online.PositionOf(session) is { } position
        && await placement.IsSeriaRoomAsync(position.TownId, position.AreaId, ct).ConfigureAwait(false);

    public ValueTask<BeanstalkFeedResult?> FeedAsync(SelectedSessionIdentity session, BusinessSlot slot,
        IEffectFootprintRecorder footprint, CancellationToken ct) =>
        FeedAsync(session, slot, null, clock.GetUtcNow(), footprint, ct);

    internal async ValueTask<BeanstalkFeedResult?> FeedAsync(SelectedSessionIdentity session, BusinessSlot slot,
        ItemReference? inventorySource, DateTimeOffset at, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        if (!sessions.IsInWorld(session) || online.StandingOf(session) is null
            || admission.Conflict(ActivityAdmission.TownItemAction, session) is not null
            || (inventorySource is null && !await InSeriaRoomAsync(session, standing: false, ct).ConfigureAwait(false))
            || await ActiveAsync(at, ct).ConfigureAwait(false) is not { } active)
            return null;
        var stage = await state.ReadStageAsync(active.SeasonId, session.CharacterId, ct).ConfigureAwait(false);
        if (rules.Cultivation(stage, slot) is not { } plan || !slot.Space.IsCarriedItemSpace()) return null;
        var source = inventorySource;
        if (source is null && slots.Find(session.CharacterId, slot) is { } bound)
            source = await bound.Container.GetAsync(slot.Index, ct).ConfigureAwait(false);
        if (source is null || source.ItemId != plan.Cost.ItemId) return null;
        var usePlan = await use.PlanAsync(session, slot, source, at, ct).ConfigureAwait(false);
        if (usePlan.Status != ItemUsability.Allowed) return null;

        // Material consumption owns the one potion debit and the MaterialConsumed event.
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var debit = await materials.ConsumeAsync(session, [plan.Cost], ct).ConfigureAwait(false);
        if (!debit.Success) return null;
        footprint.RecordInventorySlots(session, [slot]);
        if (usePlan.Effects.Count > 1)
            await effects.ApplyAsync(new(session.AccountId, session.CharacterId, at, footprint, session),
                usePlan.Effects.Skip(1).ToArray(), ct).ConfigureAwait(false);
        await state.SaveStageAsync(active.SeasonId, session.CharacterId, plan.NextStage, ct).ConfigureAwait(false);
        return new(plan.NextStage, debit.Debits.Single());
    }

    public async ValueTask AwardLeavesAsync(DungeonClearSettled clear, CancellationToken ct)
    {
        if (await ActiveAsync(clear.SettledAt, ct).ConfigureAwait(false) is null) return;
        if (await rules.LeafRewardAsync(clear, ct).ConfigureAwait(false) is { } grant)
            await delivery.GrantByMailAsync(clear.Account, clear.Character, [grant], "魔豆藤叶",
                ct, new(null, $"beanstalk-leaves:{clear.RunId.Value:N}:{clear.Character.Value}")).ConfigureAwait(false);
    }
}
