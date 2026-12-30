using System.Collections.Immutable;

namespace Dfo.Server.Abstractions.Events;

/// <summary>One native box and its four material templates in the client's color order.</summary>
public sealed record LuckyBalloonItems(int BoxId, ImmutableArray<int> Darts);

public interface ILuckyBalloonItemContentSource
{
    LuckyBalloonItems? Load();
}
