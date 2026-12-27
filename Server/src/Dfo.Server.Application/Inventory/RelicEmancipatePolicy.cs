using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

/// <summary>Each source piece names its own relic and materials. The ticket selects a block, never an output.</summary>
internal sealed class RelicEmancipatePolicy : IEquipmentEmancipatePolicy
{
    private const int Legacy = 18;
    public IReadOnlySet<int> TicketTypes { get; } = Enumerable.Range(8, 11).ToHashSet();

    public EquipmentEmancipateDefinition? Select(EmancipateTicketDefinition ticket,
        IReadOnlyList<EquipmentEmancipateDefinition> blocks)
    {
        if (!TicketTypes.Contains(ticket.TicketType)) return null;
        if (ticket.TicketType == Legacy && (ticket.ReinforcementCap is not (>= 0 and <= 31)
            || ticket.AmplificationCap is not (>= 0 and <= 31) || ticket.ForgingCap is not (>= 0 and <= 8)))
            return null;
        var matches = blocks.Where(x => x.Type == ticket.TicketType).ToArray();
        // The content reader also returns empty pairs for malformed input lists.
        return matches is [{ Growth: null, Inputs.Count: > 0, Outputs: [{ Count: 1 }] } block] ? block : null;
    }

    public ValueTask<EquipmentEmancipateRejection> CheckAsync(EmancipateTicketDefinition ticket, ItemSnapshot target,
        CancellationToken cancellationToken)
    {
        if (target.EquipmentUnlockAt is not null) return ValueTask.FromResult(EquipmentEmancipateRejection.Locked);
        // An unfinished option change must be resolved on the old template first.
        return ValueTask.FromResult(target.AmplifyType > 4 || target.RandomOptionChangeState != 0
            || target.RandomOptionChange is not (0, 0, 0)
            ? EquipmentEmancipateRejection.NotApplicable : EquipmentEmancipateRejection.None);
    }

    public ItemSnapshot Retain(EmancipateTicketDefinition ticket, ItemSnapshot before, ItemSnapshot transformed)
    {
        // The relic is bound. Discard seal history, weapon effects and all magic-option state.
        var relic = transformed with
        {
            Attribute = 0,
            SealFlag = 0,
            TradeRestriction = before.TradeRestriction == 0 ? (byte)1 : before.TradeRestriction,
            Rune = 0,
            RandomOption0 = new(0, 0, 0),
            RandomOption1 = new(0, 0, 0),
            RandomOption2 = new(0, 0, 0),
            RandomOptionState = 0,
            RandomOptionChangedIndex = byte.MaxValue,
            RandomOptionChange = new(0, 0, 0),
            RandomOptionChangeState = 0,
        };
        if (ticket.TicketType != Legacy)
            return relic with
            {
                AmplifyType = 0, AmplifyValue = 0, GenuineUpgrade = 0,
                EnchantCardId = 0, EnchantUpgradeCount = 0,
                EmblemSocketCount = 0, EmblemId1 = 0, EmblemId2 = 0,
            };

        // AmplifyValue is the purified stat. Its upgrade level also uses the low five attribute bits.
        var limit = before.AmplifyType == 0 ? ticket.ReinforcementCap : ticket.AmplificationCap;
        return relic with
        {
            Attribute = (byte)Math.Min(before.ReinforcementLevel, limit!.Value),
            GenuineUpgrade = (byte)Math.Min(before.GenuineUpgrade, ticket.ForgingCap!.Value),
        };
    }
}
