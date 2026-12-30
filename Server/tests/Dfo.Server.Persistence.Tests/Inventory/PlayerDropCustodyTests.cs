using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Inventory;
using Dfo.Server.Persistence.PrivateStore;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Dfo.Server.Persistence.Tests.Inventory;

/// <summary>Player drop custody as written to the real schema.</summary>
public sealed class PlayerDropCustodyTests : IDisposable
{
    private static readonly CharacterId Seller = new(71);
    private static readonly ContainerId Bag = new("character:71:Main");


    private readonly string directory = Path.Combine(Path.GetTempPath(), $"dfo-stall-{Guid.NewGuid():N}");
    private readonly string path;
    private readonly DomainTransactionScope scope = TestRequired.TransactionScope();

    public PlayerDropCustodyTests()
    {
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "stall.db");
        _ = TestSqlite.Open(path, scope);
        using var connection = TestSqlite.External($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO accounts(account_id,m_id) VALUES(1,'one'),(2,'two');
            INSERT INTO characters(character_id,account_id,name,job,grow_type,level,exp,delete_flag) VALUES
                (71,1,'seller',0,0,1,0,0),(72,2,'buyer',0,0,1,0,0);
            """;
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        TestSqlite.DeleteDirectory(directory, recursive: true);
    }

    private static ItemSnapshot Sword() => new() { ItemId = 123, LegacyKind = 1, Type = ItemTraits.Equipment, Count = 1,
        InstanceValue = 4321, Durability = 31, Attribute = 7 };

    private static ItemSnapshot Stones(int count) => new() { ItemId = 3037, LegacyKind = 2, Type = ItemTraitClassification.For(2, 3037),
        Count = count, IsPile = true };

    private SqliteItemDomainStore Items() => new(path, contentsEvents: TestRequired.NoContentsEvents);

    private Task InTransaction(Func<IItemDomainStoreSession, IPlayerDropCustody, Task> body) => TestGameplay.RunAsync(async () =>
    {
        await using var transaction = scope.Begin();
        var items = Items().SessionIn(scope.Current!);
        await body(items, (IPlayerDropCustody)items);
        await transaction.CommitAsync(default);
    });

    [Fact]
    public async Task Aborted_drop_leaves_the_original_equipment_in_the_bag()
    {
        await InTransaction(async (items, _) =>
            await items.PutAsync(Bag, 9, await items.CreateAsync(Sword(), default), default));
        await TestGameplay.RunAsync(async () =>
        {
            await using var transaction = scope.Begin();
            var items = Items().SessionIn(scope.Current!);
            var record = await items.TakeAsync((await items.GetAsync(Bag, 9, default))!, null, default);
            await ((IPlayerDropCustody)items).HoldAsync(new(Guid.NewGuid(), new(Guid.NewGuid()), Seller), record, 1, default);
        });
        await InTransaction(async (items, floor) =>
        {
            Assert.Empty(await floor.ListDropsAsync(default));
            Assert.Equal(123, (await items.GetAsync(Bag, 9, default))!.ItemId);
        });
    }

    [Fact]
    public async Task Equipment_stack_and_gold_survive_sessions_and_cannot_be_taken_twice()
    {
        var sword = new PlayerDropKey(Guid.NewGuid(), new(Guid.NewGuid()), Seller);
        var stones = sword with { Id = Guid.NewGuid() };
        var gold = sword with { Id = Guid.NewGuid() };
        ItemRecord? original = null;
        await InTransaction(async (items, floor) =>
        {
            await items.PutAsync(Bag, 9, await items.CreateAsync(Sword() with { AmplifyValue = 11, EnchantCardId = 42 }, default), default);
            await items.PutAsync(Bag, 20, await items.CreateAsync(Stones(20), default), default);
            original = await items.TakeAsync((await items.GetAsync(Bag, 9, default))!, null, default);
            await floor.HoldAsync(sword, original, 1, default);
            await floor.HoldAsync(stones, await items.TakeAsync((await items.GetAsync(Bag, 20, default))!, 3, default), 3, default);
            await floor.HoldAsync(gold, null, 100, default);
        });
        await InTransaction(async (items, floor) =>
        {
            Assert.Equal(3, (await floor.ListDropsAsync(default)).Count);
            Assert.Equal(17, (await items.GetAsync(Bag, 20, default))!.Count);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                floor.TakeDropAsync(sword with { Owner = new(72) }, 123, 1, default).AsTask());
            var restored = (await floor.TakeDropAsync(sword, 123, 1, default))!;
            Assert.Equal(original!.ItemUid, restored.ItemUid);
            Assert.Equal(original.Snapshot.ToCore(), restored.Snapshot.ToCore());
            await items.PutAsync(Bag, 9, restored, default);
            await items.PutAsync(Bag, 21, (await floor.TakeDropAsync(stones, 3037, 3, default))!, default);
            Assert.Null(await floor.TakeDropAsync(gold, 0, 100, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => floor.TakeDropAsync(gold, 0, 100, default).AsTask());
            Assert.Empty(await floor.ListDropsAsync(default));
        });
    }
}
