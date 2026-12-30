using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Events;

/// <summary>Resolves action 131 against the actual slot inside the write unit. The general
/// compound protocol supports more recipes than this right-click action does.</summary>
internal sealed class ActivityCompoundDomainService(IBusinessInventorySlotDomainService slots, IRecipeCraftDomainService recipes,
    BeanstalkRuleService vine, JewelryBattleRuleService jewelry, BeanstalkDomainService beanstalk)
    : IActivityCompoundDomainService
{
    public async ValueTask<ActivityCompoundResult> UseAsync(SelectedSessionIdentity session, BusinessSlot slot,
        DateTimeOffset at, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        // Identify the route only. Cultivation and crafting each validate their own active source.
        if (!slot.Space.IsCarriedItemSpace() || slots.Find(session.CharacterId, slot) is not { } bound
            || await bound.Container.GetAsync(slot.Index, ct).ConfigureAwait(false) is not { } source)
            throw new OpeningRejectedException(OpeningRejection.WrongItem, "Missing activity source.");
        if (!jewelry.IsFragment(source.ItemId))
        {
            switch (vine.ItemAction(source.ItemId))
            {
                case BeanstalkItemAction.Cultivate:
                    var feed = await beanstalk.FeedAsync(session, slot, source, at, footprint, ct).ConfigureAwait(false)
                        ?? throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Beanstalk cultivation is unavailable.");
                    return new ActivityCompoundResult.Cultivated(feed);
                case BeanstalkItemAction.CraftPotion:
                    break;
                default:
                    throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "No activity recipe for this source.");
            }
        }

        var crafted = await recipes.CraftAsync(session, slot, 1, at, footprint, ct).ConfigureAwait(false);
        return new ActivityCompoundResult.Crafted(crafted.Inventory);
    }
}
