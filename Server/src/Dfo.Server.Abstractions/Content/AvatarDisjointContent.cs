namespace Dfo.Server.Abstractions.Content;

public sealed record AvatarDisjointEntry(int ItemId, int Weight, int Count, bool Special);

public sealed record AvatarDisjointPool(int PickCount, IReadOnlyList<AvatarDisjointEntry> Entries)
{
    public long TotalWeight { get; } = Entries.Sum(entry => (long)entry.Weight);
}

public sealed record AvatarDisjointTemplate(int Grade, bool Timed, bool ProhibitsDisjoint);

public interface IAvatarDisjointDefinitionSource
{
    ValueTask<AvatarDisjointTemplate?> GetAvatarAsync(int itemId, CancellationToken ct);
    IReadOnlyList<AvatarDisjointPool> RewardPools(int grade);
}
