using System.Collections.Immutable;

namespace Dfo.Server.Abstractions.Events;

public sealed record SnorkelingPhase(int ChanceTicket, int MainOffer);

public sealed record SnorkelingReward(int ItemId, int Count);

/// <summary>Rewards are coral followed by four fish. Each row of the weight table is one equipment level.</summary>
public sealed record SnorkelingRewardGroup(ImmutableArray<SnorkelingReward> Rewards,
    ImmutableArray<ImmutableArray<int>> FishWeightsByLevel);

public sealed record SnorkelingDefinition(int Upgrade, IReadOnlyDictionary<int, SnorkelingPhase> Phases,
    SnorkelingRewardGroup Regular, SnorkelingRewardGroup Outfitted);

public interface ISnorkelingContentSource
{
    SnorkelingDefinition? Load();
}
