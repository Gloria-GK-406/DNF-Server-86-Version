using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed class InventoryExpansionRuleService(IInventoryExpansionDefinitionSource content,
    IStackableActionDefinitionSource actions) : IInventoryExpansionRuleService
{
    public ValueTask<AccountCargoDefinition> AccountCargoAsync(CancellationToken ct) => content.AccountCargoAsync(ct);
    public async ValueTask<InventoryExpansionGrant?> ItemAsync(int itemId, int current, CancellationToken ct)
    {
        var fixedGrant = await content.ItemAsync(itemId, ct).ConfigureAwait(false);
        if (fixedGrant is not null) return fixedGrant;

        var action = await actions.GetAsync(itemId, ct).ConfigureAwait(false);
        if (action is not { IsReadable: true, ActionOperands: [], MinimumLevel: <= 1, MaximumLevel: >= 86,
                ExpiresAtUnixSeconds: 0 })
            return null;
        // Fixed kits above name an absolute target. These actions advance one stage on the existing track.
        return action.Action switch
        {
            // The old kit specifies a 16-slot target and a 152-slot cap, incompatible with the 8 → 24 track.
            "[upgrade cargo]" when itemId != 490001778 => new(InventoryExpansionKind.PersonalCargo, Math.Max(8, current) + 16),
            "[upgrade inventory]" => new(InventoryExpansionKind.Main, current + 8),
            "[upgrade account cargo]" when current > 0 &&
                NextTier(await AccountCargoAsync(ct).ConfigureAwait(false), current) is { } next =>
                new(InventoryExpansionKind.AccountCargo, next.Capacity),
            _ => null,
        };
    }

    public AccountCargoTier? NextTier(AccountCargoDefinition definition, int current) => Next(definition, current);
    public bool CanUpgrade(InventoryExpansionGrant grant, int current, AccountCargoDefinition account, bool purchase) => grant.Kind switch
    {
        InventoryExpansionKind.PersonalCargo => (current == 0 || current is >= 8 and <= 200 && (current - 8) % 16 == 0)
            && grant.Parameter is >= 24 and <= 200 && (grant.Parameter - 8) % 16 == 0
            && (purchase ? grant.Parameter == Math.Max(current, 8) + 16 : grant.Parameter > Math.Max(current, 8)),
        InventoryExpansionKind.Main => current is 0 or 8 or 16 && grant.Parameter == current + 8 && grant.Parameter <= 24,
        InventoryExpansionKind.Avatar => current is >= 0 and < 105 && current % 7 == 0 && grant.Parameter == current + 7,
        InventoryExpansionKind.AccountCargo => Next(account, current) is { } next && next.Capacity == grant.Parameter
            && (!purchase || next.ProductId > 0 && next.ProductId == grant.ProductId),
        _ => false,
    };
    internal static AccountCargoTier? Next(AccountCargoDefinition definition, int current)
    {
        if (current == 0) return definition.Tiers.FirstOrDefault();
        for (var i = 0; i + 1 < definition.Tiers.Count; i++)
            if (definition.Tiers[i].Capacity == current) return definition.Tiers[i + 1];
        return null;
    }
}
