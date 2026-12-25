using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Mail;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.PrivateStore;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure;
using Dfo.Server.Persistence;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Scheduling;

/// <summary>
/// The two scheduled tasks that return goods by mail, when a letter cannot be written: the registered tasks,
/// command bus and mailbox over the real schema.
/// </summary>
public sealed class ExpiryMailFailureTests
{
    private const int Refused = 1, Buyer = 4;

    /// <remarks>
    /// The refused listing is always the oldest, so every run meets it first. Sold, the seller's payout is the second
    /// letter of its settlement: the buyer's letter, already written, has to go back with it.
    /// </remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_listing_whose_letter_is_refused_stays_whole_while_later_listings_settle_every_run(bool sold)
    {
        using var world = new World();
        var refused = await world.ListAsync(seller: Refused, expiresInHours: 1, bid: sold ? 700 : null);
        var expired = await world.ListAsync(seller: 2, expiresInHours: 2);
        var bought = await world.ListAsync(seller: 3, expiresInHours: 3, bid: 900);
        world.RefuseLettersTo(Refused);
        world.Clock.Advance(TimeSpan.FromHours(4));

        AssertOnlyTheRefusal(await world.FailAsync("auction.expiry"), "Auction expiry failed for some listings.");
        world.AssertUntouched(refused);
        Assert.Equal(AuctionListingState.Expired, world.State(expired));
        Assert.Equal(AuctionListingState.Sold, world.State(bought));
        Assert.Equal(World.Pile, world.MailedItems(2));
        Assert.Equal(World.Deposit, world.MailedGold(2));
        Assert.Equal(World.Pile, world.MailedItems(Buyer));
        Assert.Equal(900 - 45 + World.Deposit, world.MailedGold(3));

        for (var round = 0; round < 3; round++)
        {
            var later = await world.ListAsync(seller: 2, expiresInHours: 1);
            world.Clock.Advance(TimeSpan.FromHours(2));
            AssertOnlyTheRefusal(await world.FailAsync("auction.expiry"), "Auction expiry failed for some listings.");
            Assert.Equal(AuctionListingState.Expired, world.State(later));
            world.AssertUntouched(refused);
            Assert.Equal((round + 2) * World.Pile, world.MailedItems(2));
        }

        world.AcceptLetters();
        await world.RunAsync("auction.expiry");
        await world.RunAsync("auction.expiry");
        Assert.Equal(sold ? AuctionListingState.Sold : AuctionListingState.Expired, world.State(refused));
        Assert.Equal(sold ? 0 : World.Pile, world.MailedItems(Refused));
        Assert.Equal(sold ? 700 - 35 + World.Deposit : World.Deposit, world.MailedGold(Refused));
        Assert.Equal(sold ? 2 * World.Pile : World.Pile, world.MailedItems(Buyer));
        Assert.Equal(sold ? 2 : 1, world.Scalar("SELECT COUNT(*) FROM auction_trades"));
        Assert.Equal(0, world.Scalar("SELECT COUNT(*) FROM auction_custody"));
    }

    [Fact]
    public async Task A_refused_return_letter_keeps_the_stall_goods_and_is_reported_as_itself()
    {
        using var world = new World();
        await world.LayOutAsync(seller: Refused, lines: 2);
        world.Execute("CREATE TRIGGER refuse_letter BEFORE INSERT ON mailbox_attachments WHEN (SELECT COUNT(*) FROM mailbox_attachments)>0 "
            + "BEGIN SELECT RAISE(ABORT,'letter refused'); END;");

        for (var round = 0; round < 2; round++)
        {
            AssertOnlyTheRefusal(await world.FailAsync("private-store.return"), "Private store return failed.");
            Assert.Equal(2 * World.Pile, world.Scalar("SELECT SUM(item_count) FROM private_store_custody"));
            Assert.Equal(0, world.Scalar("SELECT COUNT(*) FROM mailbox_messages"));
        }

        world.AcceptLetters();
        await world.RunAsync("private-store.return");
        await world.RunAsync("private-store.return");
        Assert.Equal(0, world.Scalar("SELECT COUNT(*) FROM private_store_custody"));
        Assert.Equal(2 * World.Pile, world.MailedItems(Refused));
    }

    /// <summary>The run reports the storage's own refusal, and calls nothing it confirmed as rolled back uncertain.</summary>
    private static void AssertOnlyTheRefusal(Exception error, string message)
    {
        var report = Assert.IsType<AggregateException>(error);
        Assert.StartsWith(message, report.Message, StringComparison.Ordinal);
        Assert.Contains("letter refused", Assert.IsType<SqliteException>(Assert.Single(report.InnerExceptions)).Message, StringComparison.Ordinal);
        Assert.False(TransactionOutcomeUncertainException.Contains(error));
    }

    private sealed class World : IDisposable
    {
        public const int Pile = 30, Deposit = 500;
        private const int Item = 3037;
        private readonly string directory = Path.Combine(Path.GetTempPath(), "dfo-expiry-mail-" + Guid.NewGuid().ToString("N"));
        private readonly string path;
        private readonly ServiceProvider provider;

        public World()
        {
            path = Path.Combine(directory, "expiry.db");
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Database:Path"] = path, ["Game:DailyResetTime"] = "06:00:00" }).Build();
            var services = new ServiceCollection().AddLogging();
            new InfrastructureModule().ConfigureServices(services, config);
            new PersistenceModule().ConfigureServices(services, config);
            new ApplicationModule().ConfigureServices(services, config);
            services.AddSessionSafetyStandIns();
            services.AddSingleton(TestRequired.Absent<INotificationBus>());
            services.AddSingleton<IItemPlacementDefinitionSource>(new NpcShopTestContent());
            services.AddSingleton<IMailItemDefinitionSource>(new Tradable());
            services.AddSingleton<TimeProvider>(Clock);
            provider = services.BuildServiceProvider();
            _ = provider.GetRequiredService<SqliteDatabase>();
            Execute("INSERT INTO accounts(account_id,m_id) VALUES(1,'a'),(2,'b'),(3,'c'),(4,'d'); "
                + "INSERT INTO characters(character_id,account_id,name,job,level,slot_index) VALUES(1,1,'a',0,2,0),(2,2,'b',0,2,0),(3,3,'c',0,2,0),(4,4,'d',0,2,0); "
                + "INSERT INTO character_stats(character_id,carried_gold) VALUES(1,0),(2,0),(3,0),(4,0)");
        }

        public AdvanceableTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 9, 24, 0, 0, 0, TimeSpan.Zero));

        public Task RunAsync(string task) => TestScheduledTasks.RunActualAsync(provider, task).AsTask();

        public async Task<Exception> FailAsync(string task) =>
            await Record.ExceptionAsync(() => RunAsync(task)) ?? throw new InvalidOperationException("The run reported no failure.");

        /// <summary>One pile on the item market, with the top bid already held when there is one.</summary>
        public async Task<long> ListAsync(int seller, int expiresInHours, long? bid = null)
        {
            var now = Clock.GetUtcNow();
            AuctionListingId id = default;
            await WriteAsync(async items =>
            {
                var store = provider.GetRequiredService<IAuctionDomainStore>();
                id = await store.InsertAsync(new(default, AuctionMarket.Items, AuctionListingState.Active, new CharacterId(seller),
                    new AccountId(seller), "seller"u8.ToArray(), Item, Pile, Pile, 0, new(100, 3000), null, null, null, Deposit, 500,
                    now, now.AddHours(expiresInHours), null), default);
                await ((IAuctionItemCustodySession)items).AcceptAuctionLotAsync(id, await items.CreateAsync(Goods(), default), default);
                if (bid is { } amount) Assert.True(await store.SetBidAsync(id, amount, new CharacterId(Buyer), new AccountId(Buyer), default));
            });
            return id.Value;
        }

        public Task LayOutAsync(int seller, int lines) => WriteAsync(async items =>
        {
            for (byte line = 0; line < lines; line++)
                await ((IPrivateStoreItemCustodySession)items).AcceptPrivateStoreLineAsync(new(seller), line, 100,
                    await items.CreateAsync(Goods(), default), default);
        });

        public void RefuseLettersTo(int recipient) => Execute("CREATE TRIGGER refuse_letter BEFORE INSERT ON mailbox_attachments "
            + $"WHEN (SELECT receiver_character_id FROM mailbox_messages WHERE message_id=NEW.message_id)={recipient} "
            + "BEGIN SELECT RAISE(ABORT,'letter refused'); END;");

        public void AcceptLetters() => Execute("DROP TRIGGER refuse_letter");

        public AuctionListingState State(long listing) => (AuctionListingState)Scalar($"SELECT state FROM auction_listings WHERE listing_id={listing}");

        /// <summary>Still open with its whole lot held, and no letter, payout or trade of it anywhere.</summary>
        public void AssertUntouched(long listing)
        {
            Assert.Equal(AuctionListingState.Active, State(listing));
            Assert.Equal(Pile, Scalar($"SELECT item_count FROM auction_custody WHERE listing_id={listing}"));
            Assert.Equal(0, Scalar($"SELECT COUNT(*) FROM auction_trades WHERE listing_id={listing}"));
            Assert.Equal(0, Scalar($"SELECT COUNT(*) FROM mailbox_messages WHERE receiver_character_id={Refused}"));
            // The buyer's only letter is the lot of the other sold listing.
            Assert.Equal(1, Scalar($"SELECT COUNT(*) FROM mailbox_messages WHERE receiver_character_id={Buyer}"));
        }

        public long MailedItems(int recipient) => Mailed(recipient, "item_count", "stackable");
        public long MailedGold(int recipient) => Mailed(recipient, "gold_amount", "gold");

        private long Mailed(int recipient, string value, string kind) => Scalar($"SELECT COALESCE(SUM(a.{value}),0) FROM mailbox_attachments a "
            + $"JOIN mailbox_messages m ON m.message_id=a.message_id WHERE m.receiver_character_id={recipient} AND a.asset_kind='{kind}'");

        public long Scalar(string sql) => Command(sql, command => Convert.ToInt64(command.ExecuteScalar()));
        public void Execute(string sql) => Command(sql, command => command.ExecuteNonQuery());

        public void Dispose()
        {
            provider.Dispose();
            SqliteTestPools.ClearOwned(path);
            Directory.Delete(directory, true);
        }

        private T Command<T>(string sql, Func<SqliteCommand, T> run)
        {
            using var connection = new SqliteConnection(SqliteTestPools.ConnectionString(path));
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return run(command);
        }

        private Task WriteAsync(Func<IItemDomainStoreSession, Task> write) => TestGameplay.RunAsync(provider, async () =>
        {
            var scope = provider.GetRequiredService<DomainTransactionScope>();
            await using var transaction = scope.Begin();
            await write(provider.GetRequiredService<IItemDomainStore>().SessionIn(scope.Current!));
            await transaction.CommitAsync(default);
        });

        private static ItemSnapshot Goods() => new() { ItemId = Item, LegacyKind = 2, Type = ItemTraitClassification.For(2, Item), Count = Pile, IsPile = true };

        private sealed class Tradable : IMailItemDefinitionSource
        {
            public ValueTask<MailItemDefinition?> GetAsync(int itemId, CancellationToken ct) =>
                ValueTask.FromResult<MailItemDefinition?>(new(MailItemAttachType.Free, "test declaration", null));
        }
    }
}
