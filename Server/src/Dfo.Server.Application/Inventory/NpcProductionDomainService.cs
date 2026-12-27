using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class NpcProductionRuleService(INpcProductionContentSource content)
{
    // The content source checks the NPC role, the actual unrestricted menu page and the drawing together.
    public ValueTask<NpcProductionDefinition?> FindAsync(int recipeId, CancellationToken ct) =>
        content.FindAsync(recipeId, ct);
}

internal sealed class NpcProductionDomainService(NpcProductionRuleService rules,
    ISelectedSessionDomainService sessions, ITownAreaDomainService towns, ICharacterActivityAdmission admission,
    ICharacterBusinessInventoryDomainService inventories, IOpeningEffectPlanRuleService materials,
    IPackageOpeningRuleService rewards, IOpeningInventoryDomainService inventory) : INpcProductionDomainService
{
    public async ValueTask<NpcProductionReceipt?> TryProduceAsync(SelectedSessionIdentity session, int recipeId,
        int quantity, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        var recipe = await rules.FindAsync(recipeId, ct).ConfigureAwait(false);
        if (recipe is null) return null;
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        if (!sessions.IsInWorld(session) || towns.Find(session.CharacterId)?.Session != session
            || admission.Conflict(ActivityAdmission.TownItemAction, session) is not null)
            throw new OpeningRejectedException(OpeningRejection.NoSession, "NPC production requires a town session.");
        if (quantity is < 1 or > 1000 || recipe.Gold <= 0 || recipe.Gold > int.MaxValue / quantity)
            throw new OpeningRejectedException(OpeningRejection.InvalidRequest, "Invalid production quantity or cost.");

        var bag = inventories.GetStore(session.CharacterId, BusinessInventoryStoreKind.Item);
        var held = new List<OpeningHeldItem>();
        foreach (var space in new[] { BusinessInventorySpace.Material, BusinessInventorySpace.QuickSlot })
        {
            var items = await bag.GetContainer(space, isDefault: true).GetAllAsync(ct).ConfigureAwait(false);
            held.AddRange(items.Select(item => new OpeningHeldItem(new(space, item.SlotIndex), item)));
        }
        var costs = materials.MaterialCosts([recipe.Material], quantity, held, now);
        var prepared = await rewards.PrepareAsync([new(recipe.ProductId, quantity)], now, ct).ConfigureAwait(false);
        if (prepared is not [{ Item.Placement: { WorldClass: ItemWorldClass.Interchangeable,
                Destination.Space: BusinessInventorySpace.Material }, Item.PremiumType: 0 }])
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Expected a material product.");

        var effects = materials.MaterialCraftEffects(costs, prepared[0]).Insert(0, new SpendGoldEffect(recipe.Gold * quantity));
        var result = await inventory.ApplyAsync(session, effects, now, footprint, ct).ConfigureAwait(false);
        if (result.Inventory.Rewards.Length > byte.MaxValue || costs.Items.Length > byte.MaxValue)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Production exceeds the receipt limit.");
        return new(new(result.Inventory, costs.Items), result.Applied.Changes<GoldEffectChange>().Single().Remaining);
    }
}
