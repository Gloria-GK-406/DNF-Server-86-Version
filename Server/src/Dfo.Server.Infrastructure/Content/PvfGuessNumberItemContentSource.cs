using System.Collections.Frozen;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Events;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfGuessNumberItemContentSource(PvfActivityStackableIndex index) : IGuessNumberItemContentSource
{
    private readonly Lazy<GuessNumberItems?> items = new(() => Read(index));

    public GuessNumberItems? Load() => items.Value;

    private static GuessNumberItems? Read(PvfActivityStackableIndex index)
    {
        var digits = new Dictionary<int, int>();
        int? box = null;
        foreach (var item in index.Find("[guess number item]", "[expert town potion]"))
        {
            if (item.Extension is not null || item.Action is not [_, { Kind: PvfTokenKind.Int32, Value: >= -1 and <= 9 } digit,
                { Kind: PvfTokenKind.Int32, Value: 1 }]) continue;
            if (digit.Value == -1)
            {
                // Fixed digits can have aliases, but the world-drop source must be unambiguous.
                if (box is not null) return null;
                box = item.ItemId;
            }
            digits.Add(item.ItemId, digit.Value);
        }
        return box is { } source && digits.Values.Distinct().Count() == 11
            ? new(source, digits.ToFrozenDictionary()) : null;
    }
}
