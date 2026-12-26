namespace Dfo.Server.Abstractions.World;

public sealed record SeizeMoneyDeadline(DungeonRunId RunId, long RoomVersion, DateTimeOffset At);

public interface ISeizeMoneyDomainService
{
    IReadOnlyList<SeizeMoneyDeadline> Pending();
    ValueTask<IReadOnlyList<ushort>> ExpireAsync(SeizeMoneyDeadline deadline, CancellationToken ct);
}
