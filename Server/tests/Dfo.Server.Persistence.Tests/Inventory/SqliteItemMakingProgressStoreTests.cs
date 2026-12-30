using Dfo.Server.Data.Characters;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Inventory;
using Dfo.Server.Persistence.Tests.Support;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Inventory;

public sealed class SqliteItemMakingProgressStoreTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"dfo-making-{Guid.NewGuid():N}.db");
    private static readonly CharacterId First = new(1);
    private static readonly CharacterId Second = new(2);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Totals_follow_the_character_and_the_callers_transaction(bool resident)
    {
        var characters = new CharacterSide(path, registerConnections: false);
        var scope = characters.Scope;
        await using (var database = new SqliteDatabase(path, scope, keepConnections: resident))
        {
            var store = new SqliteItemMakingProgressStore(database);
            await TestGameplay.RunAsync(async () =>
            {
                await using (var tx = scope.Begin())
                {
                    await database.ExecuteAsync("""
                        INSERT INTO characters(character_id, account_id, name, slot_index)
                        VALUES(1,7,'first',0),(2,7,'second',1);
                        """, _ => { }, default);
                    Assert.Equal(0, await store.ReadAsync(First, 0, default));
                    await store.WriteAsync(First, 10, ushort.MaxValue, default);
                    await store.WriteAsync(First, 0, 19, default);
                    await store.WriteAsync(First, 0, 20, default);
                    await store.WriteAsync(First, 3, 0, default);
                    await store.WriteAsync(Second, 0, 5, default);
                    Assert.Equal(20, await store.ReadAsync(First, 0, default));
                    Assert.Equal(0, await store.ReadAsync(Second, 10, default));
                    await tx.CommitAsync(default);
                }

                await using (scope.Begin())
                {
                    await store.WriteAsync(First, 0, 27, default);
                    Assert.Equal(27, await store.ReadAsync(First, 0, default));
                    Assert.True(await characters.Roster.SoftDeleteAsync(First, default));
                    Assert.Empty(await store.ReadNonzeroAsync(First, default));
                }
                Assert.Equal(20, await store.ReadAsync(First, 0, default));
                Assert.Equal(5, await store.ReadAsync(Second, 0, default));
            });
        }

        // Reopening after a process restart cannot reuse the old ledger's TEMP triggers.
        ClearPools();
        await using var reopened = new SqliteDatabase(path, scope, keepConnections: resident);
        var reloaded = new SqliteItemMakingProgressStore(reopened);
        await TestGameplay.RunAsync(async () =>
        {
            Assert.Equal(new CharacterSkillPointSlotState[] { new(0, 20), new(10, ushort.MaxValue) },
                await reloaded.ReadNonzeroAsync(First, default));
            Assert.True(await characters.PerCall.SoftDeleteAsync(First, default));
            Assert.Empty(await reloaded.ReadNonzeroAsync(First, default));
            Assert.Equal(5, await reloaded.ReadAsync(Second, 0, default));
        });
    }

    [Fact]
    public async Task Rejects_invalid_categories_totals_and_writes_outside_a_write_transaction()
    {
        var scope = TestRequired.TransactionScope();
        using var database = TestSqlite.Open(path, scope);
        var store = new SqliteItemMakingProgressStore(database);
        await TestGameplay.RunAsync(async () =>
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ReadAsync(First, 11, default).AsTask());
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.WriteAsync(First, 11, 0, default).AsTask());
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.WriteAsync(First, 0, -1, default).AsTask());
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.WriteAsync(First, 0, 65536, default).AsTask());
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteAsync(First, 0, 1, default).AsTask());
            await using var tx = scope.Begin(readOnly: true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteAsync(First, 0, 1, default).AsTask());
        });
    }

    private void ClearPools()
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = path };
        using var writer = TestSqlite.External(builder.ToString());
        SqliteConnection.ClearPool(writer);
        builder.Mode = SqliteOpenMode.ReadOnly;
        using var reader = TestSqlite.External(builder.ToString());
        SqliteConnection.ClearPool(reader);
    }

    public void Dispose()
    {
        ClearPools();
        TestSqlite.DeleteFile(path);
    }
}
