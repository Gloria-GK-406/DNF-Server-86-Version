namespace Dfo.Server.Abstractions.Content;

/// <summary>One title-change item entry from <c>etc/aradtitlechange_main.etc</c> joined with <c>etc/aradtitlechange_sub.etc</c>.</summary>
public sealed record TitleChangeDefinition(
    int SourceItemId,
    IReadOnlyList<TitleChangeTargetDefinition> Targets);

public sealed record TitleChangeTargetDefinition(
    int TargetItemId,
    int SuccessRate,
    IReadOnlyList<TitleChangeWeightedResult> SuccessResults,
    IReadOnlyList<TitleChangeWeightedResult> FailureResults);

public sealed record TitleChangeWeightedResult(int ItemId, int Weight);

public interface ITitleChangeDefinitionSource
{
    ValueTask<TitleChangeDefinition?> FindAsync(int sourceItemId, CancellationToken cancellationToken);
}
