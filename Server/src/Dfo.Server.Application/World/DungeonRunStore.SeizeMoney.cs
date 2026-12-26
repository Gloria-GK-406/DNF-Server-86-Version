using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Abstractions.World;

namespace Dfo.Server.Application.World;

internal sealed class SeizeMoneyDomainService(DungeonRunStore.TimerService runs, TimeProvider clock, IEventService events)
    : ISeizeMoneyDomainService
{
    public IReadOnlyList<SeizeMoneyDeadline> Pending() => runs.PendingSeizeMoney();

    public async ValueTask<IReadOnlyList<ushort>> ExpireAsync(SeizeMoneyDeadline deadline, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var run = runs.Find(deadline.RunId);
        if (run is null || run.RoomVersion != deadline.RoomVersion || deadline.At > now) return [];
        var remaining = runs.StageSeizeMoneyExpiry(deadline, now);
        if (remaining.Count != 0)
            await events.EnqueueAsync(new DungeonMapCleared(run.RunId, run.Layout.DungeonId, run.Difficulty,
                run.CurrentCell, run.CurrentRoomMapId, run.RoomVersion, now, [.. run.Participants])
                { IsBossRoom = true }, ct).ConfigureAwait(false);
        return remaining;
    }
}

internal sealed partial class DungeonRunStore
{
    internal sealed partial class TimerService
    {
        public IReadOnlyList<SeizeMoneyDeadline> PendingSeizeMoney()
        {
            lock (store.gate)
            {
                var pending = new List<SeizeMoneyDeadline>();
                foreach (var run in store.runsById.Values)
                    if (run.Layout.WaitsForSeizeMoneyDeaths(run.CurrentCell)
                        && run.Cells[run.CurrentCell].SeizeMoneyDeadline is { } at)
                        pending.Add(new(run.RunId, run.RoomVersion, at));
                return pending;
            }
        }

        public IReadOnlyList<ushort> StageSeizeMoneyExpiry(SeizeMoneyDeadline deadline, DateTimeOffset now)
        {
            GameplayWriteAssertion.Writing(nameof(TimerService) + "." + nameof(StageSeizeMoneyExpiry));
            var tx = transactions.Current is { IsReadOnly: false } active
                ? active : throw new InvalidOperationException("Seize Money expiry requires a write transaction.");
            lock (store.gate)
            {
                if (now < deadline.At || !store.runsById.TryGetValue(deadline.RunId, out var run)
                    || run.RoomVersion != deadline.RoomVersion || !run.Layout.WaitsForSeizeMoneyDeaths(run.CurrentCell)
                    || run.ClearedAt is not null || run.Participants.Length == 0) return [];
                var cell = run.Cells[run.CurrentCell];
                if (cell.SeizeMoneyDeadline != deadline.At || cell.ClearOpen || cell.IsCleared
                    || run.Claims.Deaths.Keys.Any(actor => actor.Cell == run.CurrentCell)) return [];
                var remaining = cell.SuppressibleEnemies(_ => true);
                if (remaining.Count == 0 || !cell.WillClearAfterDeath(remaining[0], remaining)) return [];
                tx.Enlist((this, deadline), () => new SeizeMoneyExpiry(this, run, cell, deadline, now, remaining));
                return remaining;
            }
        }

        private sealed class SeizeMoneyExpiry(TimerService owner, DungeonRunAggregate run, DungeonCellAggregate cell,
            SeizeMoneyDeadline deadline, DateTimeOffset now, IReadOnlyList<ushort> remaining) : ITransactionParticipant
        {
            public bool CommitCanFail => false;

            public ValueTask PrepareAsync(CancellationToken ct)
            {
                lock (owner.store.gate)
                    if (owner.store.runsById.GetValueOrDefault(run.RunId) != run || run.RoomVersion != deadline.RoomVersion
                        || cell.SeizeMoneyDeadline != deadline.At || cell.ClearOpen || cell.MechanismBlocksClear
                        || run.Claims.Deaths.Keys.Any(actor => actor.Cell == run.CurrentCell)
                        || !remaining.SequenceEqual(cell.SuppressibleEnemies(_ => true))
                        || !cell.WillClearAfterDeath(remaining[0], remaining))
                        throw new InvalidOperationException("Seize Money room changed before expiry.");
                return ValueTask.CompletedTask;
            }

            public ValueTask CommitAsync(CancellationToken ct)
            {
                lock (owner.store.gate)
                {
                    cell.SuppressEnemies(remaining);
                    cell.SeizeMoneyDeadline = null;
                    cell.MarkClearedAt(now);
                    run.RuntimeRevision++;
                }
                return ValueTask.CompletedTask;
            }

            public ValueTask RollbackAsync(CancellationToken ct) => ValueTask.CompletedTask;
        }
    }
}
