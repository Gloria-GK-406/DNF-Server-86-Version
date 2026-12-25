using Dfo.Server.Persistence.Inventory;
using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Inventory;

public sealed class EquipmentUnlockDeadlineQueryPlanTests
{
    [Theory]
    [InlineData(42)]
    [InlineData(null)]
    public void ReadDue_drives_from_deadlines_and_probes_slots_by_core(int? character)
    {
        var path = Path.GetTempFileName();
        try
        {
            using var db = new SqliteConnection($"Data Source={path};Pooling=False");
            db.Open();
            CharacterDatabaseSchema.Ensure(db);
            using var command = db.CreateCommand();
            command.CommandText = "EXPLAIN QUERY PLAN " + SqliteEquipmentUnlockDeadlineTable.ReadDueSql;
            command.Parameters.AddWithValue("@at", DateTimeOffset.UnixEpoch.UtcTicks);
            command.Parameters.AddWithValue("@character", (object?)character ?? DBNull.Value);
            command.Parameters.AddWithValue("@limit", 100);

            using var reader = command.ExecuteReader();
            var plan = new List<string>();
            while (reader.Read())
                plan.Add(reader.GetString(3));

            Assert.Collection(plan,
                outer => Assert.Contains("idx_items_equipment_unlock_at", outer),
                inner => Assert.Contains("idx_item_slots_core (core_uid=?)", inner));
        }
        finally { File.Delete(path); }
    }
}
