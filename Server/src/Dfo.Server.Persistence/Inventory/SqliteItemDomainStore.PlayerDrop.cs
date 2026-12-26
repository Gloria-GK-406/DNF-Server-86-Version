using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Persistence.Database;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Inventory;

internal sealed partial class SqliteItemDomainStoreSession : IPlayerDropCustody
{
    public ValueTask HoldAsync(PlayerDropKey key, ItemRecord? record, int count, CancellationToken ct)
    {
        Active();
        var storage = new FloorStorage(owner, key);
        return record is null
            ? storage.InsertAsync(new("gold", 0, 0, count, null), ct)
            : AcceptCustodyAsync(storage, record, ct);
    }

    public async ValueTask<ItemRecord?> TakeDropAsync(PlayerDropKey key, int itemId, int count, CancellationToken ct)
    {
        Active();
        var storage = new FloorStorage(owner, key);
        var held = await storage.FindAsync(ct).ConfigureAwait(false);
        if (held is null || held.ItemId != itemId || held.Count != count || (held.Kind == "gold") != (itemId == 0))
            throw new InvalidOperationException("Floor and custody disagree.");
        if (itemId != 0) return await TakeCustodyAsync(storage, null, ct).ConfigureAwait(false);
        await storage.TakeAsync(count, count, ct).ConfigureAwait(false);
        return null;
    }

    public async ValueTask<IReadOnlyList<(PlayerDropKey Key, int ItemId, int Count)>> ListDropsAsync(CancellationToken ct)
    {
        Active();
        var rows = new List<(PlayerDropKey, int, int)>();
        await using var command = await owner.CommandAsync(ct).ConfigureAwait(false);
        command.CommandText = "SELECT drop_id, run_id, owner_id, item_id, item_count FROM player_drop_custody ORDER BY rowid";
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            rows.Add((new(Guid.Parse(reader.GetString(0)), new(Guid.Parse(reader.GetString(1))), new(reader.GetInt32(2))),
                reader.GetInt32(3), reader.GetInt32(4)));
        return rows;
    }

    private sealed class FloorStorage(SqliteDatabaseParticipant participant, PlayerDropKey key) : CustodyStorage(participant)
    {
        protected override string Table => "player_drop_custody";
        protected override string Key => "drop_id=@drop AND run_id=@run AND owner_id=@owner";
        protected override string InsertColumns => "drop_id,run_id,owner_id";
        protected override string InsertValues => "@drop,@run,@owner";
        protected override void Bind(SqliteCommand command)
        {
            command.Parameters.AddWithValue("@drop", key.Id.ToString());
            command.Parameters.AddWithValue("@run", key.Run.Value.ToString());
            command.Parameters.AddWithValue("@owner", key.Owner.Value);
        }
    }
}
