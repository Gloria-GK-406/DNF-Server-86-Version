using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Inventory;

public sealed record NpcProductionDefinition(int NpcId, int MenuId, int RecipeId,
    RecipeAmount Material, int Gold, int ProductId);

public interface INpcProductionContentSource
{
    ValueTask<NpcProductionDefinition?> FindAsync(int recipeId, CancellationToken ct);
}

public sealed record NpcProductionReceipt(RecipeCraftReceipt Craft, int GoldAfter);

public interface INpcProductionDomainService
{
    /// <summary>Null leaves unrelated template requests to their existing materials-only path.</summary>
    ValueTask<NpcProductionReceipt?> TryProduceAsync(SelectedSessionIdentity session, int recipeId, int quantity,
        DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct);
}
