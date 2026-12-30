using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Events;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfLuckyBalloonItemContentSource(PvfActivityStackableIndex index) : ILuckyBalloonItemContentSource
{
    private readonly Lazy<LuckyBalloonItems?> items = new(() => Read(index));

    public LuckyBalloonItems? Load() => items.Value;

    private static LuckyBalloonItems? Read(PvfActivityStackableIndex index)
    {
        const string action = "[lucky balloon item]";
        var boxes = index.Find(action, "[expert town potion]")
            .Where(row => row.Extension is { } extension && PvfStackableExtensions.MatchesAction(action, extension))
            .Take(2).ToArray();
        if (boxes is not [var box] || box.Action is not [_, { Kind: PvfTokenKind.Int32, Value: -1 },
                { Kind: PvfTokenKind.Int32, Value: 1 }]) return null;
        var darts = box.Extension!.Values.Select(value => value.Value).ToArray();
        return darts.All(index.IsPassiveMaterial) ? new(box.ItemId, [.. darts]) : null;
    }
}
