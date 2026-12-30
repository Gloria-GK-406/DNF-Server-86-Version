using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class SkillPointBookDomainService(
    IItemUseEffectRuleService uses,
    ICharacterItemUseDomainService itemUse,
    IApplyEffectsDomainService effects,
    ICharacterDomainService characters,
    ICharacterEntryTable bonuses,
    IEventService events,
    TimeProvider clock) : ISkillPointBookDomainService
{
    public async ValueTask<ItemUseApplication?> TryUseAsync(SelectedSessionIdentity session, BusinessSlot source,
        ItemReference item, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var rule = await uses.RuleForAsync(item.ItemId, ct).ConfigureAwait(false);
        if (rule?.SkillPoints is not { } grant) return null;
        var at = clock.GetUtcNow();
        var facts = !rule.IsReadable ? null : await itemUse.FactsAsync(session.CharacterId,
            uses.CooldownFor(item.ItemId, rule), at, ct).ConfigureAwait(false);
        var plan = uses.Build(rule, source, item, facts, currentPetUid: null, at);
        if (plan.Status != ItemUsability.Allowed)
            return new(plan.Status, item.ItemId, item.Count);
        if (plan.Effects.OfType<ConsumeFromContainerEffect>().Count(x => x.Slot == source
            && x.ExpectedItemId == item.ItemId && x.Count == 1) != 1)
            return new(ItemUsability.NotAUsableItem, item.ItemId, item.Count);

        var bonus = await bonuses.FindBonusPointsAsync(session.CharacterId, ct).ConfigureAwait(false);
        if (bonus is null) return new(ItemUsability.CharacterStateUnavailable, item.ItemId, item.Count);
        var expected = new CharacterSkillPointBasisState(bonus.BonusSp, bonus.BonusTp);
        var next = new CharacterSkillPointBasisState(
            checked(bonus.BonusSp + grant.Sp), checked(bonus.BonusTp + grant.Tp));
        var applied = await effects.ApplyAsync(new(session.AccountId, session.CharacterId, at, footprint, session),
            [.. plan.Effects, new SetCharacterBonusPointsEffect(expected, next)], ct).ConfigureAwait(false);
        var points = await characters.Get(session.CharacterId).RemainingSkillPointsAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Skill point book projection is unavailable.");
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var remaining = applied.Changes<ContainerConsumptionChange>()
            .LastOrDefault(x => x.Slot == source)?.RemainingCount ?? item.Count;
        await events.EnqueueAsync(
            new Dfo.Server.Abstractions.Achievements.ItemUsed(session.CharacterId, item.ItemId, 1), ct)
            .ConfigureAwait(false);
        return new(ItemUsability.Allowed, item.ItemId, remaining, applied) { SkillPoints = points };
    }
}
