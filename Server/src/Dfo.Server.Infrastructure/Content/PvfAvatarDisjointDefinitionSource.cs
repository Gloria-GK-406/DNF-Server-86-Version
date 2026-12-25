using Microsoft.Extensions.Logging;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Content;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfAvatarDisjointDefinitionSource(PvfArchiveProvider provider, ICeraShopDefinitionSource items,
    ILogger<PvfAvatarDisjointDefinitionSource> logger)
    : IAvatarDisjointDefinitionSource, IContentWarmup
{
    public string Name => "avatar-disjoint";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(pools.Value.Count == 0 ? 0 : 1);

    private static readonly PvfField<int> Grade = PvfField.Int32("[grade]", optional: true);
    private static readonly PvfField<IReadOnlyList<string>> ResultFiles = PvfField.Strings("[result info file list]");
    private readonly Lazy<Dictionary<int, IReadOnlyList<AvatarDisjointPool>>> pools = new(() =>
    {
        try
        {
            return ReadPools(provider.Archive);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            logger.LogWarning(ex, "Invalid or missing avatar disjoint data in etc/avatardisjointinfo.etc or its result files");
            return [];
        }
    });

    public async ValueTask<AvatarDisjointTemplate?> GetAvatarAsync(int itemId, CancellationToken ct)
    {
        if (pools.Value.Count == 0) return null;
        var item = await items.GetItemAsync(itemId, ct).ConfigureAwait(false);
        if (item is not { Kind: CeraShopItemKind.Avatar, Avatar: not null }) return null;
        var archive = provider.Archive;
        var document = PvfDocument.Open(archive, item.Source).AtRoot();
        var restricted = document.Sections.Where(section => section.Name == "[impossible contents]")
            .SelectMany(section => section.Values)
            .Any(token => token.IsString
                && archive.ResolveString(token.Value).Trim().Trim('[', ']').ToLowerInvariant() is "disjoint" or "convert avatar");
        var timed = document.Sections.Any(section => section.Name is "[usable period]" or "[expiration date]"
            && (section.Values.Count != 1 || section.Values[0] is not { Kind: PvfTokenKind.Int32, Value: 0 }));
        return new(document.Read(Grade), timed, restricted);
    }

    public IReadOnlyList<AvatarDisjointPool> RewardPools(int grade) =>
        pools.Value.TryGetValue(grade, out var result) ? result : [];

    private static Dictionary<int, IReadOnlyList<AvatarDisjointPool>> ReadPools(PvfArchive archive)
    {
        var index = PvfDocument.Open(archive, "etc/avatardisjointinfo.etc").AtRoot();
        var points = index.Read(PvfField.Int32List("[avatar grade point]"));
        if (points.Count % 2 != 0) throw new InvalidDataException("Incomplete avatar grade point pair.");
        var grades = new Dictionary<int, int>();
        for (var i = 0; i < points.Count; i += 2)
            if (!grades.TryAdd(points[i], points[i + 1]))
                throw new InvalidDataException($"Duplicate avatar grade {points[i]}.");

        var result = new Dictionary<int, IReadOnlyList<AvatarDisjointPool>>();
        var paths = PvfListFile.Paths(archive, "stackable/stackable.lst", PvfListDuplicates.First, "stackable/");
        var validated = new HashSet<int>();
        foreach (var file in index.Read(ResultFiles))
        {
            var path = "etc/" + file.Replace('\\', '/');
            var table = PvfDocument.Open(archive, path).AtRoot();
            var range = table.Read(PvfField.Int32List("[min max value]"));
            if (range.Count != 2 || range[0] > range[1])
                throw new InvalidDataException($"Invalid avatar point range in '{path}'.");
            var matches = grades.Where(pair => pair.Value >= range[0] && pair.Value <= range[1]).ToArray();
            if (matches.Length == 0) continue;

            var pools = table.ReadAll(PvfField.Int32List("[result info]"))
                .Select(values => ParsePool(values, path)).ToArray();
            if (pools.Length == 0 || pools.Sum(pool => (long)pool.PickCount) > ushort.MaxValue
                || pools.Sum(pool => (long)pool.PickCount * pool.Entries.Max(entry => entry.Count)) > int.MaxValue)
                throw new InvalidDataException($"Invalid avatar reward count in '{path}'.");
            foreach (var entry in pools.SelectMany(pool => pool.Entries))
            {
                if (!validated.Add(entry.ItemId)) continue;
                if (!paths.TryGetValue(entry.ItemId, out var itemPath)
                    || PvfDocument.Open(archive, itemPath).AtRoot().Sections
                        .FirstOrDefault(section => section.Name == "[stackable type]")?.Values.FirstOrDefault()
                        is not { IsString: true } token || archive.ResolveString(token.Value) != "[avatar emblem]")
                    throw new InvalidDataException($"Invalid emblem {entry.ItemId} in '{path}'.");
            }
            foreach (var (grade, _) in matches)
                if (!result.TryAdd(grade, pools))
                    throw new InvalidDataException($"Overlapping avatar grade {grade} in '{path}'.");
        }
        for (var grade = 1; grade <= 3; grade++)
            if (!result.ContainsKey(grade)) throw new InvalidDataException($"Missing avatar reward grade {grade}.");
        return result;
    }

    internal static AvatarDisjointPool ParsePool(IReadOnlyList<int> values, string path)
    {
        if (values.Count < 5 || (values.Count - 1) % 4 != 0 || values[0] <= 0)
            throw new InvalidDataException($"Invalid [result info] in '{path}'.");
        var entries = new List<AvatarDisjointEntry>();
        for (var i = 1; i < values.Count; i += 4)
        {
            if (values[i] <= 0 || values[i + 1] <= 0 || values[i + 2] <= 0 || values[i + 3] is not (0 or 1))
                throw new InvalidDataException($"Invalid [result info] row at {i} in '{path}'.");
            entries.Add(new(values[i], values[i + 1], values[i + 2], values[i + 3] != 0));
        }
        return new(values[0], entries.AsReadOnly());
    }
}
