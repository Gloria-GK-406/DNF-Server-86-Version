namespace Dfo.Server.Abstractions.Events;

public sealed record GuessNumberItems(int Box, IReadOnlyDictionary<int, int> DigitsByItem);

public interface IGuessNumberItemContentSource
{
    GuessNumberItems? Load();
}
