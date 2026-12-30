using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class MaterialDomainService(ISelectedSessionDomainService sessions, IItemDeliveryDomainService delivery,
    MaterialBalanceDomainService balances, ICharacterBusinessInventoryDomainService inventory,
    IMaterialConsumptionDomainService consumption, IMaterialConsumptionRuleService rules) : IMaterialDomainService
{
    public ValueTask<ItemDeliveryReceipt> AddAsync(SelectedSessionIdentity owner, int itemId, int count, CancellationToken ct)
    {
        DemandCurrent(owner, itemId);
        return delivery.GrantToInventoryAsync(owner.AccountId, owner.CharacterId, [new(itemId, count)],
            "材料发放", ct, mailOverflow: false, options: ItemDeliveryOptions.FullInventory);
    }

    public async ValueTask<long> CountAsync(SelectedSessionIdentity owner, int itemId, CancellationToken ct)
    {
        DemandCurrent(owner, itemId);
        if (SpecialItemIds.IsBalance(itemId))
            return await balances.CountAsync(owner.AccountId, owner.CharacterId, itemId, ct).ConfigureAwait(false);
        return (await StacksAsync(owner, itemId, ct).ConfigureAwait(false)).Sum(x => (long)x.Count);
    }

    public async ValueTask<bool> TryConsumeAsync(SelectedSessionIdentity owner, int itemId, int count, CancellationToken ct)
    {
        DemandCurrent(owner, itemId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        if (SpecialItemIds.IsBalance(itemId))
            return await balances.TryConsumeAsync(owner.AccountId, owner.CharacterId, itemId, count, ct).ConfigureAwait(false);
        var costs = new List<MaterialCost>();
        foreach (var stack in await StacksAsync(owner, itemId, ct).ConfigureAwait(false))
        {
            var take = Math.Min(count, stack.Count);
            costs.Add(new(stack.BusinessSlot!.Value, itemId, take));
            count -= take;
            if (count == 0) return (await consumption.ConsumeAsync(owner, costs, ct).ConfigureAwait(false)).Success;
        }
        return false;
    }

    private void DemandCurrent(SelectedSessionIdentity owner, int itemId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(itemId);
        if (!sessions.IsInWorld(owner)) throw new InvalidOperationException("A current character is required.");
    }

    private async ValueTask<IEnumerable<ItemReference>> StacksAsync(SelectedSessionIdentity owner, int itemId, CancellationToken ct)
    {
        if (AccountMaterialCatalog.TryGetSlotIndex(itemId, out var index))
        {
            var bag = inventory.GetStore(owner.CharacterId, BusinessInventoryStoreKind.Item)
                .GetContainer(BusinessInventorySpace.SharedMaterial);
            var item = await bag.GetAsync(index, ct).ConfigureAwait(false);
            return item is not null && rules.IsConsumable(item, itemId) ? [item] : [];
        }
        var held = await inventory.FindCarriedItemsAsync(owner.CharacterId, itemId, ct).ConfigureAwait(false);
        return (held ?? []).Where(x => x.BusinessSlot is { } slot && slot.Space.IsCarriedItemSpace()
            && rules.IsConsumable(x, itemId)).OrderBy(x => x.BusinessSlot!.Value.Space).ThenBy(x => x.SlotIndex);
    }
}
