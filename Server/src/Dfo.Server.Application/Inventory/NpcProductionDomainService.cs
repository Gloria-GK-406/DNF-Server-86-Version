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
    // Mode 1 carries no NPC identifier. Limit this exception to the reviewed service list.
    public static bool IsMenuRecipe(int id) => id is >= 5057 and <= 5085 or 5101 or 5102;

    public ValueTask<NpcProductionDefinition?> FindAsync(int recipeId, CancellationToken ct) =>
        IsMenuRecipe(recipeId) ? content.FindAsync(recipeId, ct) : ValueTask.FromResult<NpcProductionDefinition?>(null);
}

internal sealed class NpcProductionDomainService(NpcProductionRuleService rules,
    ISelectedSessionDomainService sessions, ITownAreaDomainService towns, ICharacterActivityAdmission admission,
    ICharacterBusinessInventoryDomainService inventories, IOpeningEffectPlanRuleService materials,
    IPackageOpeningRuleService rewards, IOpeningInventoryDomainService inventory) : INpcProductionDomainService
{
    public async ValueTask<NpcProductionReceipt?> TryProduceAsync(SelectedSessionIdentity session, int recipeId,
        int quantity, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        if (!NpcProductionRuleService.IsMenuRecipe(recipeId)) return null;
        var recipe = await rules.FindAsync(recipeId, ct).ConfigureAwait(false)
            ?? throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Missing NPC production declaration.");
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
