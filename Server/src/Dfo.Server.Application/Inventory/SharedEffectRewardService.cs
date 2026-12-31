using System.Collections.Immutable;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class SharedEffectRewardService(IPackageOpeningRuleService packages,
    IOpeningInventoryDomainService inventory, ICharacterDomainService characters)
{
    internal static SharedEffectRow Select(IReadOnlyList<SharedEffectRow> rows, int draw)
    {
        // A single cosmetic row has no alternative outcome, even on legacy half-weight fireworks.
        if (rows is [{ PoolId: <= 0 } only]) return only;
        if (rows.Sum(x => (long)x.Weight) != 100000 || draw is < 0 or >= 100000)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid shared effect distribution.");
        foreach (var row in rows)
        {
            draw -= row.Weight;
            if (draw < 0) return row;
        }
        throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Missing shared effect outcome.");
    }

    public async ValueTask<OpeningEffectsApplication> ApplyAsync(SelectedSessionIdentity session, int pool,
        IReadOnlyList<DomainEffect> costs, DateTimeOffset at, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        var definition = await packages.DefinitionAsync(pool, OpeningPackageKind.Package, ct).ConfigureAwait(false);
        if (definition.Kind != OpeningPackageKind.Package || definition.MaterialCount != 0 || definition.GoldCost != 0
            || definition.RequiredActivity != OpeningPackageActivity.None || definition.UsesSeriaLuck
            || definition.Pools.IsEmpty || !definition.FixedRewards.IsEmpty || definition.LotteryProgress is not null)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid shared effect reward pool.");
        // The ordinary booster command reserves a pet slot. Here the actual inventory-only
        // grants determine capacity, including any slot released by the source in this transaction.
        var job = await OpenerJob.ReadAsync(characters, session, ct).ConfigureAwait(false);
        var drawn = packages.Roll(definition, new([], default, job), Random.Shared.Next());
        var expanded = await packages.ExpandAsync(drawn, job, Random.Shared.Next(), ct).ConfigureAwait(false);
        var grants = await packages.PrepareAsync(expanded, at, ct).ConfigureAwait(false);
        if (grants.IsEmpty) throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Empty shared effect reward.");
        var plan = ImmutableArray.CreateBuilder<DomainEffect>();
        plan.AddRange(costs);
        OpeningEffectPlanRuleService.AppendGrants(plan, grants,
            await inventory.ReadPremiumsAsync(session, ct).ConfigureAwait(false), at, ItemDeliveryMode.InventoryOnly);
        return await inventory.ApplyAsync(session, plan.ToImmutable(), at, footprint, ct).ConfigureAwait(false);
    }
}
