using Microsoft.Data.Sqlite;

namespace DbMigrate;

internal static class PlayerDropUpgrade
{
    internal static void Apply(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS player_drop_custody(drop_id TEXT PRIMARY KEY NOT NULL,run_id TEXT NOT NULL,owner_id INTEGER NOT NULL,kind TEXT NOT NULL CHECK(kind IN('equipment','stackable','gold')),item_uid INTEGER NOT NULL DEFAULT 0,item_id INTEGER NOT NULL,item_count INTEGER NOT NULL CHECK(item_count>0),item_core BLOB,CHECK(kind!='equipment' OR (item_uid>0 AND item_count=1)),CHECK(kind!='stackable' OR (item_uid=0 AND item_core IS NOT NULL)));
            CREATE UNIQUE INDEX IF NOT EXISTS ux_player_drop_equipment ON player_drop_custody(item_uid) WHERE kind='equipment';
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }
}
