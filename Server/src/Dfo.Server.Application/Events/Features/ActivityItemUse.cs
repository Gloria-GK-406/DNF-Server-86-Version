using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Events;

/// <summary>Checks the active item once for both the event menu and the inventory action.
/// Neither a recipe ingredient nor an event reward is an active item.</summary>
internal sealed class ActivityItemUse(ISelectedSessionDomainService sessions, ICharacterItemUseDomainService characters,
    IItemUseEffectRuleService rules, IConsumableStateDomainService usage)
{
    internal async ValueTask<ItemUsePlan> PlanAsync(SelectedSessionIdentity player, BusinessSlot slot, ItemReference item,
        DateTimeOffset at, CancellationToken ct)
    {
        if (!sessions.IsInWorld(player) || item.BusinessSlot != slot || !slot.Space.IsCarriedItemSpace()
            || slot.Space == BusinessInventorySpace.TowerQuickSlot || item.Snapshot.EquipmentLockId != 0
            || await rules.RuleForAsync(item.ItemId, ct).ConfigureAwait(false) is not
            {
                IsReadable: true, IsConsumedOnUse: true, ConsumeItems.Count: 0, SummonsApc: false,
                SharedEffectSelector: null, ClientOnlyEffect: false, GrantsReviveCoin: false, SkillPoints: null,
                ResetsSkills: false, PetRenameCard: false, ReinforcementPotion: null, PreventsStreetAssault: false,
            } rule)
            return new(ItemUsability.NotAUsableItem, []);

        var candidate = await characters.FactsAsync(player.CharacterId, rules.CooldownFor(item.ItemId, rule), at, ct)
            .ConfigureAwait(false);
        var used = rule.DailyLimit is null ? null : await usage.UsageAsync(player.CharacterId, item.ItemId, ct).ConfigureAwait(false);
        // Both activities require town. The ordinary planner owns level, job, place, cooldown and daily usage.
        var plan = rules.Build(rule, slot, item, candidate, null, at, situation: new(null, used));
        if (plan.Status != ItemUsability.Allowed) return plan;

        // Only a single debit plus the ordinary usage bookkeeping may accompany the event action.
        if (plan.Effects is not [ConsumeFromContainerEffect { Count: 1 } cost, ..]
            || cost.Slot != slot || cost.ExpectedItemId != item.ItemId
            || plan.Effects.Skip(1).Any(effect => effect is not (StartItemCooldownEffect or SetItemUsageStateEffect)))
            return new(ItemUsability.NotAUsableItem, []);
        return plan;
    }
}
