using System.Collections.Immutable;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed class ItemMakingDomainService(ItemMakingRuleService rules,
    IItemMakingProgressStore progress, ICharacterDomainService characters, IEquipmentQualitySeedSource seeds)
{
    internal async ValueTask<ItemMakingDecision> PrepareAsync(CharacterId id, ItemMakingRequirement drawing,
        ImmutableArray<RecipeAmount> required, CancellationToken ct, bool conversion = false)
    {
        var category = ItemMakingRuleService.Category(drawing.Category);
        var character = await characters.Get(id).ProgressAsync(ct).ConfigureAwait(false)
            ?? throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Missing crafting character.");
        var points = await progress.ReadAsync(id, category, ct).ConfigureAwait(false);
        var roll = rules.Prepare(drawing, category, character.Level, points, Random.Shared.Next(), conversion);
        return ItemMakingRuleService.ResolveRewards(roll, required, roll.RequiresQualitySeed ? seeds.Next() : null);
    }

    internal ValueTask ApplyAsync(CharacterId id, ItemMakingDecision decision, CancellationToken ct) =>
        decision.Change is { Gain: > 0 } change
            ? progress.WriteAsync(id, change.Category, decision.PointsAfter, ct)
            : ValueTask.CompletedTask;
}
