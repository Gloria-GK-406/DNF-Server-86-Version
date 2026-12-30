using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Events;

/// <summary>The growth reinforcement coupon reinforces only the registered growth weapon, within its own period.</summary>
internal sealed class GrowthEquipmentReinforcement(IGrowthEquipmentDomainService growth,
    GrowthEquipmentRuleService rules) : IEquipmentReinforcementParticipant
{
    public ValueTask<bool> AcceptsMaterialAsync(EquipmentReinforcementAttempt attempt, ItemSnapshot material, DateTimeOffset at,
        CancellationToken ct) =>
        rules.IsReinforcementCoupon(material.ItemId)
            ? growth.CanUseReinforcementCouponAsync(attempt.Session, attempt.TargetItem, material.Lifetime, at, ct)
            : ValueTask.FromResult(!rules.HandlesCoupon(material.ItemId));
}
