using System.Collections.Immutable;
using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Inventory;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfItemMakingDefinitionSource(PvfArchiveProvider provider) : IItemMakingDefinitionSource, Dfo.Server.Abstractions.Content.IContentWarmup
{
    private const string Path = "etc/itemmakingskill.etc";
    private static readonly PvfField<IReadOnlyList<int>> Limits = PvfField.Int32List("[itemmaking exp limit]");
    private static readonly PvfField<IReadOnlyList<int>> Gain = PvfField.Int32List("[itemmaking exp]");
    private static readonly PvfField<int> Difference = PvfField.Int32("[itemmaking level limit]");
    private static readonly PvfField<IReadOnlyList<int>> Upgrades = PvfField.Int32List("[upgrade with compound]");

    private readonly Lazy<ItemMakingTable> table = new(() => Parse(PvfDocument.Open(provider.Archive, Path)));
    public string Name => "item-making-levels";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Load().Levels.Length);
    }

    public ItemMakingTable Load() => table.Value;

    internal static ItemMakingTable Parse(PvfDocument document)
    {
        var levels = document.Read(Limits);
        var gains = document.Read(Gain);
        var difference = document.Read(Difference);
        var upgrades = document.Read(Upgrades);
        if (levels.Count < 2 || levels.Count % 2 != 0 || levels[0] != 0 || levels[1] != 1
            || gains is not [> 0 and <= ushort.MaxValue, > 0 and <= ushort.MaxValue]
            || difference <= 0 || upgrades.Count % 7 != 0)
            throw new InvalidDataException($"Invalid item making table in {Path}.");

        var thresholds = ImmutableArray.CreateBuilder<ItemMakingThreshold>(levels.Count / 2);
        for (var i = 0; i < levels.Count; i += 2)
        {
            if (levels[i] > ushort.MaxValue || levels[i + 1] > byte.MaxValue
                || i > 0 && (levels[i] <= levels[i - 2] || levels[i + 1] < levels[i - 1]))
                throw new InvalidDataException($"Invalid item making threshold at {i / 2}.");
            thresholds.Add(new(levels[i], levels[i + 1]));
        }

        var rows = ImmutableDictionary.CreateBuilder<int, ItemMakingUpgrade>();
        for (var i = 0; i < upgrades.Count; i += 7)
        {
            var first = Band(i + 1);
            var second = Band(i + 4);
            if (upgrades[i] <= 0 || first.Weight + second.Weight != 10000
                || !rows.TryAdd(upgrades[i], new(first, second)))
                throw new InvalidDataException($"Invalid item making upgrade row at {i / 7}.");
        }
        // The A21 archive includes a ninth upgrade row, but only eight experience thresholds.
        if (Enumerable.Range(1, thresholds.Count).Any(level => !rows.ContainsKey(level)))
            throw new InvalidDataException($"Missing item making upgrade row in {Path}.");
        return new(thresholds.MoveToImmutable(), gains[0], gains[1], difference, rows.ToImmutable());

        ItemMakingBand Band(int i)
        {
            if (upgrades[i] < 0 || upgrades[i + 1] < upgrades[i] || upgrades[i + 1] > 31
                || upgrades[i + 2] is < 0 or > 10000)
                throw new InvalidDataException($"Invalid reinforcement band in {Path}.");
            return new((byte)upgrades[i], (byte)upgrades[i + 1], upgrades[i + 2]);
        }
    }
}
