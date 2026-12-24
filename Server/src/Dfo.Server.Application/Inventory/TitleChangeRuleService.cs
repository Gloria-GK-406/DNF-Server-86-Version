using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Application.Inventory;

internal sealed record TitleChangeOutcome(int ResultItemId, bool IsSuccessBranch);

internal interface ITitleChangeRuleService
{
    ValueTask<TitleChangeDefinition?> DefinitionAsync(int sourceItemId, CancellationToken cancellationToken);

    /// <summary>Draws the branch and weighted outcome for <paramref name="targetItemId"/> using explicit seeds.</summary>
    TitleChangeOutcome? Draw(TitleChangeDefinition definition, int targetItemId, long branchSeed, long itemSeed);
}

/// <summary>
/// Evaluates <c>etc/aradtitlechange_main.etc</c> and <c>etc/aradtitlechange_sub.etc</c> rules.
/// A rate of 10000 always selects the success table, 0 always selects the failure table (used by
/// items like 10007725 where the upgraded pool is placed under <c>[fail title item]</c>).
/// </summary>
internal sealed class TitleChangeRuleService(ITitleChangeDefinitionSource definitions) : ITitleChangeRuleService
{
    private const int ProbabilityScale = 10_000;

    public ValueTask<TitleChangeDefinition?> DefinitionAsync(int sourceItemId, CancellationToken cancellationToken) =>
        definitions.FindAsync(sourceItemId, cancellationToken);

    public TitleChangeOutcome? Draw(TitleChangeDefinition definition, int targetItemId, long branchSeed, long itemSeed)
    {
        var target = definition.Targets.FirstOrDefault(entry => entry.TargetItemId == targetItemId);
        if (target is null) return null;

        var rate = Math.Clamp(target.SuccessRate, 0, ProbabilityScale);
        var isSuccessBranch = rate >= ProbabilityScale
            || (rate > 0 && PositiveMod(branchSeed, ProbabilityScale) < rate);
        var pool = isSuccessBranch ? target.SuccessResults : target.FailureResults;
        var chosen = DrawWeighted(pool, itemSeed);
        return chosen is null ? null : new(chosen.ItemId, isSuccessBranch);
    }

    private static TitleChangeWeightedResult? DrawWeighted(IReadOnlyList<TitleChangeWeightedResult> pool, long seed)
    {
        var total = pool.Sum(option => (long)option.Weight);
        if (total <= 0) return null;
        var roll = PositiveMod(seed, total);
        foreach (var option in pool)
        {
            if (roll < option.Weight) return option;
            roll -= option.Weight;
        }
        return pool[^1];
    }

    private static long PositiveMod(long value, long modulus)
    {
        var remainder = value % modulus;
        return remainder < 0 ? -remainder : remainder;
    }
}
