using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Content;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Creatures;

/// <summary>Evaluates PVF and instance eligibility for sealing a creature into a capsule.</summary>
/// <remarks>
/// A21 ClientStatic (VA <c>0x01510256</c>, <c>0x0290FE60</c>):
/// the client selects <c>etc/chn_creaturecapsuleforpackage.etc</c> specifically for tool 2683804.
/// Tools 2683240 and 2683241 use <c>etc/chn_creaturecapsule.etc</c>.
/// Mode 4 only targets unequipped creatures in <see cref="BusinessInventorySpace.CreatureInventory"/>.
/// </remarks>
internal sealed class CreatureSealRuleService(
    ICreatureCapsuleDefinitionSource capsules,
    IItemPlacementRuleService placements,
    IMailItemRuleService mailItemRules) : ICreatureSealRuleService
{
    public bool IsSealTool(int itemId) => capsules.SealTool(itemId) is not null;

    public async ValueTask<CreatureSealDecision> EvaluateAsync(
        ItemSnapshot tool,
        ItemSnapshot creature,
        BusinessSlot creatureSlot,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(creature);

        if (capsules.SealTool(tool.ItemId) is not { } toolKind || !tool.IsPile || tool.Count <= 0)
            return new(CreatureSealRejection.InvalidTool);
        if (tool.EquipmentLockId != 0 || tool.SortLockFlag != 0)
            return new(CreatureSealRejection.Locked);
        if (tool.Lifetime.IsExpired(now))
            return new(CreatureSealRejection.Expired);

        if (creatureSlot.Space == BusinessInventorySpace.WornCreature)
            return new(CreatureSealRejection.EquippedCreature);
        if (creatureSlot.Space != BusinessInventorySpace.CreatureInventory)
            return new(CreatureSealRejection.InvalidCreature);
        if (creature.ItemId <= 0 || creature.IsPile || creature.IsMirror
            || creature.Type != ItemTraits.Creature || creature.LegacyKind != 5)
            return new(CreatureSealRejection.InvalidCreature);
        if (creature.EquipmentLockId != 0 || creature.SortLockFlag != 0)
            return new(CreatureSealRejection.Locked);
        if (creature.Lifetime.IsExpired(now))
            return new(CreatureSealRejection.Expired);

        var tables = await capsules.GetAsync(cancellationToken).ConfigureAwait(false);
        var map = toolKind == CreatureSealTool.Sacred ? tables.PackageCapsules : tables.NormalCapsules;
        if (!map.TryGetValue(creature.ItemId, out var capsuleItemId))
            return new(CreatureSealRejection.UnsupportedCreature);

        var placement = await placements.PlacementForAsync(capsuleItemId, cancellationToken).ConfigureAwait(false);
        if (placement is null
            || placement.WorldClass != ItemWorldClass.Interchangeable
            || placement.Destination.Space != BusinessInventorySpace.Consumable)
            return new(CreatureSealRejection.UnsupportedCreature);

        var attribute = await mailItemRules.InitialTradeLimitAttributeAsync(capsuleItemId, cancellationToken)
            .ConfigureAwait(false);
        return new(CreatureSealRejection.None, new(capsuleItemId, placement, attribute));
    }
}
