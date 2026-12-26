using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Application.World;

internal interface IPlayerFloor
{
    bool ContainsRun(DungeonRunId id);
    ushort? Reserve(CharacterId actor, DungeonRunState run, DungeonGroundItemDraft draft,
        NetworkConnectionId connection, ushort sequence);
}

internal sealed partial class DungeonRunStore
{
    internal sealed partial class GroundDropService
    {
        private sealed class PlayerDropPublication(
            GroundDropService service, DungeonRunAggregate run, DungeonCellAggregate cell,
            CharacterId actor, DungeonGroundItemDraft draft, ushort number, long version,
            NetworkConnectionId connection, ushort sequence) : ITransactionParticipant
        {
            public bool CommitCanFail => false;
            public ValueTask PrepareAsync(CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                service.ValidatePublication(actor, run, version);
                return ValueTask.CompletedTask;
            }

            public ValueTask CommitAsync(CancellationToken cancellationToken)
            {
                service.Publish(run, cell, draft, number, actor, connection, sequence);
                return ValueTask.CompletedTask;
            }

            // The reserved scene number is never reused, including after a rollback.
            public ValueTask RollbackAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        }

        public bool ContainsRun(DungeonRunId id)
        {
            lock (store.gate) return store.runsById.ContainsKey(id);
        }

        public ushort? Reserve(CharacterId actor, DungeonRunState run, DungeonGroundItemDraft draft,
            NetworkConnectionId connection, ushort sequence)
        {
            GameplayWriteAssertion.Writing(nameof(GroundDropService) + "." + nameof(Reserve));
            lock (store.gate)
            {
                if (store.RunOf(actor) is not { } live || live.RunId != run.RunId || live.RoomVersion != run.RoomVersion
                    || live.Cells[live.CurrentCell].Revision != run.CurrentCellState.Revision
                    || live.LastDrops.GetValueOrDefault(actor) == (connection, sequence)
                    || live.LostLandExploration?.HasExpired(clock.GetUtcNow()) == true) return null;
                var (first, granted) = live.AllocateGroundItemNumbers(1);
                if (granted != 1) return null;
                var number = checked((ushort)first);
                var tx = transactions.Current ?? throw new InvalidOperationException("Drop requires a transaction.");
                tx.Enlist(new object(), () => new PlayerDropPublication(this, live, live.Cells[live.CurrentCell],
                    actor, draft, number, run.RoomVersion, connection, sequence));
                return number;
            }
        }

        private void ValidatePublication(CharacterId actor, DungeonRunAggregate expected, long version)
        {
            lock (store.gate)
                if (store.RunOf(actor) is not { } live || live != expected || live.RoomVersion != version)
                    throw new InvalidOperationException("The room changed before drop commit.");
        }

        private void Publish(DungeonRunAggregate run, DungeonCellAggregate cell, DungeonGroundItemDraft draft, ushort number,
            CharacterId actor, NetworkConnectionId connection, ushort sequence)
        {
            lock (store.gate)
            {
                cell.AppendGroundItems([draft], number);
                cell.Revision++;
                run.RuntimeRevision++;
                run.LastDrops[actor] = (connection, sequence);
            }
        }
    }
}
