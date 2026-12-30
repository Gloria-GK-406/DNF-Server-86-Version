using System.Diagnostics;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Persistence.Characters;
using Dfo.Server.Persistence.Creatures;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Quests;
using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;
using Dfo.Server.Testing;

namespace Dfo.Server.Persistence.Tests.Database;

/// <summary>
/// The executor's use cases committing a batch at a time: what other connections see, and when.
/// </summary>
/// <remarks>
/// A job holds the ledger until it ends, so inside a job nothing it committed has been written out
/// unless a use case asked for durability; a job that ends with nothing queued behind it writes the
/// batch out before its caller resumes.
/// </remarks>
public sealed class SqliteLedgerTests : IAsyncDisposable
{
    private const string ReadLevel = "SELECT level FROM characters WHERE character_id=1";
    private const string ReadName = "SELECT name FROM characters WHERE character_id=1";
    private readonly string path = Path.Combine(Path.GetTempPath(), $"dfo-ledger-{Guid.NewGuid():N}.db");
    private readonly string connectionString;

    public SqliteLedgerTests()
    {
        this.connectionString = new SqliteConnectionStringBuilder { DataSource = this.path }.ToString();
        CharacterDatabaseSchema.Ensure(this.connectionString);
        using var connection = new SqliteConnection(this.connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO characters(character_id,account_id,name,level) VALUES(1,1,'kept',10)";
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task VerificationModeUsesTheLedgerAndPublishesAtJobEnd()
    {
        var scope = TestRequired.TransactionScope();
        var enabled = Environment.GetEnvironmentVariable("DFO_TEST_SQLITE_SESSION") == "1";
        await using (var database = TestSqlite.Open(this.path, scope))
        {
            var resident = SqliteResidentConnections.For(database.ConnectionString);
            Assert.Equal(enabled, resident is not null);
            await TestGameplay.RunAsync(async () =>
            {
                await CommitLevelAsync(scope, database, 42);
                Assert.Equal(enabled ? 10L : 42L, this.External(ReadLevel));
            });
            Assert.Equal(42L, this.External(ReadLevel));
            if (enabled)
            {
                Assert.True(resident!.Ledger.Counters.Uses > 0);
                Assert.True(resident.Ledger.Counters.Batches > 0);
            }
        }
        Assert.Null(SqliteResidentConnections.For(this.connectionString));
    }

    [Fact]
    public async Task AUseCaseCommittedOnTheExecutorReachesOtherConnectionsWhenItsJobEnds()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            Assert.Equal(10L, this.External(ReadLevel));
        });

        Assert.Equal(42L, this.External(ReadLevel));
    }

    [Fact]
    public async Task AUseCaseRolledBackTakesOnlyItsOwnWritesOutOfTheBatch()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var seen = await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            await using (var lease = scope.Begin())
            {
                await SetLevelAsync(database, 7);
                // Left without committing, which rolls it back.
            }
            await using (var lease = scope.Begin())
            {
                var level = await LevelAsync(database);
                await lease.CommitAsync(CancellationToken.None);
                return level;
            }
        });

        Assert.Equal(42L, seen);
        Assert.Equal(42L, this.External(ReadLevel));
    }

    /// <remarks>Everything before it is in the same batch, so it never reaches the disk alone.</remarks>
    [Fact]
    public async Task AUseCaseThatRequiresDurabilityIsWrittenOutWithEverythingBeforeItBeforeItSettles()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            await using (var lease = scope.Begin())
            {
                await database.ExecuteAsync("UPDATE characters SET name='durable' WHERE character_id=1",
                    _ => { }, CancellationToken.None);
                scope.Current!.RequireDurable();
                await lease.CommitAsync(CancellationToken.None);
            }

            Assert.Equal("durable", this.External(ReadName));
            Assert.Equal(42L, this.External(ReadLevel));
            // Committed is not yet on the disk; the log is synced before the use case replies.
            var counters = SqliteResidentConnections.For(database.ConnectionString)!.Ledger.Counters;
            Assert.Equal(1L, counters.DurableCommits);
            Assert.True(counters.Syncs >= 1);
        });
    }

    [Theory]
    [InlineData("quest", false)]
    [InlineData("quest", true)]
    [InlineData("character", false)]
    [InlineData("character", true)]
    [InlineData("combo", false)]
    [InlineData("combo", true)]
    [InlineData("creature", false)]
    [InlineData("creature", true)]
    public async Task FirstStorePreservesReadOnlyAndTheNextUseCaseCanWrite(string first, bool keepConnections)
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: keepConnections);

        await TestGameplay.RunAsync(async () =>
        {
            await using (var lease = scope.Begin(readOnly: true))
            {
                var transaction = scope.Current!;
                switch (first)
                {
                    case "quest":
                        new SqliteQuestDomainStore(this.path).SessionIn(transaction);
                        break;
                    case "character":
                        new SqliteCharacterDomainStore(this.path).SessionIn(transaction);
                        break;
                    case "combo":
                        new SqliteDarkKnightComboDomainStore(this.path, new SqliteCharacterComboPageTable(database))
                            .SessionIn(transaction);
                        break;
                    case "creature":
                        new SqliteCreatureDomainStore(this.path, TestRequired.NoContentsEvents).SessionIn(transaction);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(first));
                }

                var participant = transaction.Enlist<SqliteDatabaseParticipant>(database.ConnectionString,
                    () => throw new InvalidOperationException("The first store did not enlist the database."));
                Assert.True(participant.SupportsReadOnly);
                Assert.Equal(10L, await LevelAsync(database));
                await using var command = await participant.CommandAsync(CancellationToken.None);
                command.CommandText = "UPDATE characters SET level=99 WHERE character_id=1";
                var refused = await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync());
                Assert.Equal(SQLitePCL.raw.SQLITE_READONLY, refused.SqliteErrorCode);
            }

            await CommitLevelAsync(scope, database, 42);
        });

        Assert.Equal(42L, this.External(ReadLevel));
    }

    [Fact]
    public async Task AReadOutsideAnyUseCaseOnTheExecutorSeesWhatTheBatchHolds()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var seen = await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            return await LevelAsync(database);
        });

        Assert.Equal(42L, seen);
    }

    [Fact]
    public async Task WaitingForWhatWasCommittedEndsWhenTheBatchIsWrittenOut()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var pending = await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            var waiting = database.WaitCommittedAsync(CancellationToken.None).AsTask();
            Assert.False(waiting.IsCompleted);
            return waiting;
        });

        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(42L, this.External(ReadLevel));
    }

    [Fact]
    public async Task NothingIsAwaitedWhenNoBatchIsOpen()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        Assert.True(database.WaitCommittedAsync(CancellationToken.None).IsCompleted);
    }

    /// <remarks>
    /// A connection closed mid-transaction would have rolled it back; the ledger does the same, and
    /// fails the job, rather than commit half a use case with the batch or hold the ledger forever.
    /// </remarks>
    [Fact]
    public async Task AUseCaseStillOpenWhenItsJobEndsIsRolledBackAndTheLedgerIsFreeAgain()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var failure = await Record.ExceptionAsync(() => TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            _ = scope.Begin();
            await SetLevelAsync(database, 7);
        }));

        Assert.NotNull(failure);
        Assert.Equal(42L, this.External(ReadLevel));
        await TestGameplay.RunAsync(() => CommitLevelAsync(scope, database, 43));
        Assert.Equal(43L, this.External(ReadLevel));
    }

    [Fact]
    public async Task DisposingWithAnUnsettledUseCaseCancelsVisibilityWaiters()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        Task? pending = null;
        var failure = await Record.ExceptionAsync(() => TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            _ = scope.Begin();
            await SetLevelAsync(database, 7);
            pending = database.WaitCommittedAsync(default).AsTask();
            await database.DisposeAsync();
        }));

        Assert.NotNull(failure);
        Assert.NotNull(pending);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(10L, this.External(ReadLevel));
    }

    [Fact]
    public async Task DisposingTheDatabaseWritesOutTheOpenBatch()
    {
        var scope = TestRequired.TransactionScope();
        var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            await database.DisposeAsync();
        });

        Assert.Equal(42L, this.External(ReadLevel));
    }

    [Theory]
    [InlineData("write")]
    [InlineData("unleased")]
    [InlineData("readonly")]
    [InlineData("outside")]
    [InlineData("full")]
    [InlineData("conflict")]
    [InlineData("deferred")]
    public async Task LosingTheBatchStopsAtTheStatementBoundary(string scenario)
    {
        if (scenario == "deferred")
            this.External("CREATE TABLE parents(id INTEGER PRIMARY KEY); CREATE TABLE children(id INTEGER REFERENCES parents(id) DEFERRABLE INITIALLY DEFERRED);");
        if (scenario == "full") this.External("CREATE TABLE overflow_probe(data BLOB)");
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(SqliteLedgerTests).Assembly.Location, scenario, this.path },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var child = new Process { StartInfo = start };
        var output = new System.Text.StringBuilder();
        child.OutputDataReceived += (_, e) => GameplayAssertionRecorder.ObserveHostOutput(e.Data);
        child.ErrorDataReceived += (_, e) =>
        {
            GameplayAssertionRecorder.ObserveHostOutput(e.Data);
            output.AppendLine(e.Data);
        };
        child.Start();
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
        finally { if (!child.HasExited) child.Kill(); }
        var trace = output.ToString();
        if (scenario == "full" && trace.Contains("autocommit=0"))
        {
            Assert.Contains("sqlite:13 ", trace);
            Assert.Equal(0, child.ExitCode);
            Assert.Equal(99L, this.External(ReadLevel));
            return;
        }
        if (scenario == "deferred")
        {
            Assert.NotEqual(0, child.ExitCode);
            Assert.Contains("The ledger could not commit a batch", trace);
            Assert.Contains("FOREIGN KEY constraint failed", trace);
            Assert.Equal(10L, this.External(ReadLevel));
            Assert.Equal(0L, this.External("SELECT count(*) FROM children"));
            return;
        }
        Assert.Contains("autocommit=1", trace);
        Assert.True(child.ExitCode != 0, trace);
        Assert.Equal(10L, this.External(ReadLevel));
        Assert.Contains(scenario switch { "full" => "sqlite:13 ", "conflict" => "sqlite:19 ", _ => "sqlite:1 " }, trace);
        Assert.True(trace.Contains("SQLite rolled back the ledger batch") && !trace.Contains("escaped"), trace);
    }

    // Only a child process executes this entry point. Even an unexpected FailFast stays isolated.
    private static async Task Main(string[] args)
    {
        if (args is not [var scenario, var path] || !File.Exists(path)) return;
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(path, scope, keepConnections: true);
        await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            if (scenario == "deferred")
            {
                await using var invalid = scope.Begin();
                await database.ExecuteAsync("INSERT INTO children VALUES(404)", _ => { }, default);
                await invalid.CommitAsync(default);
                return;
            }
            try
            {
                await using var lease = scenario is "outside" or "full" ? null : scope.Begin(readOnly: scenario == "readonly");
                if (scenario == "full")
                {
                    var pages = await database.ReadAsync("PRAGMA page_count", (c, _) => ValueTask.FromResult((long)c.ExecuteScalar()!), CancellationToken.None);
                    var limit = await database.ReadAsync($"PRAGMA max_page_count={pages}", (c, _) => ValueTask.FromResult((long)c.ExecuteScalar()!), CancellationToken.None);
                    Console.Error.WriteLine($"pages={pages} limit={limit}");
                }
                var sql = scenario == "full"
                    ? "INSERT INTO overflow_probe VALUES(zeroblob(4194304));"
                    : scenario == "conflict"
                        ? "INSERT OR ROLLBACK INTO characters(character_id,account_id,name,level) VALUES(1,1,'dup',10)"
                        : "ROLLBACK; SELECT * FROM missing_probe";
                try
                {
                    ValueTask<int> Execute(SqliteCommand command, CancellationToken token)
                    {
                        try { return ValueTask.FromResult(command.ExecuteNonQuery()); }
                        catch (SqliteException error)
                        {
                            Console.Error.WriteLine($"autocommit={SQLitePCL.raw.sqlite3_get_autocommit(command.Connection!.Handle!)}");
                            Console.Error.WriteLine($"sqlite:{error.SqliteErrorCode} {error.Message}");
                            throw;
                        }
                    }
                    if (scenario == "unleased")
                        await database.ReadAsync((c, t) => { c.CommandText = sql; return Execute(c, t); }, CancellationToken.None);
                    else
                        await database.ReadAsync(sql, Execute, CancellationToken.None);
                }
                finally { Console.Error.WriteLine("escaped statement"); }
            }
            catch (Exception error) { Console.Error.WriteLine($"escaped use case: {error.GetType()}"); }
            try { await CommitLevelAsync(scope, database, 99); }
            catch (Exception error) { Console.Error.WriteLine($"next write: {error.GetType()}"); }
            Console.Error.WriteLine("job ending");
        });
    }

    [Fact]
    public async Task StatementErrorsWithAnIntactBatchAllowTheNextWrite()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            await using (var lease = scope.Begin())
            {
                var conflict = await Assert.ThrowsAsync<SqliteException>(() => database.ExecuteAsync(
                    "INSERT INTO characters(character_id,account_id,name,level) VALUES(1,1,'dup',10)",
                    _ => { }, CancellationToken.None).AsTask());
                Assert.Equal(SQLitePCL.raw.SQLITE_CONSTRAINT, conflict.SqliteErrorCode);
            }
            await Assert.ThrowsAsync<SqliteException>(() => database.ReadAsync<int>(ReadLevel,
                (_, _) => throw new SqliteException("busy", SQLitePCL.raw.SQLITE_BUSY), CancellationToken.None).AsTask());
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => database.ReadAsync<int>(
                (_, token) => ValueTask.FromCanceled<int>(token), new CancellationToken(true)).AsTask());
            Assert.Equal(42L, await LevelAsync(database));
            await CommitLevelAsync(scope, database, 43);
        });
        Assert.Equal(43L, this.External(ReadLevel));
    }

    private static async Task CommitLevelAsync(DomainTransactionScope scope, SqliteDatabase database, int level)
    {
        await using var lease = scope.Begin();
        await SetLevelAsync(database, level);
        await lease.CommitAsync(CancellationToken.None);
    }

    private static ValueTask<int> SetLevelAsync(SqliteDatabase database, int level) =>
        database.ExecuteAsync("UPDATE characters SET level=@level WHERE character_id=1",
            parameters => parameters.AddWithValue("@level", level), CancellationToken.None);

    private static ValueTask<long> LevelAsync(SqliteDatabase database) =>
        database.ReadAsync(ReadLevel, async (command, token) => Convert.ToInt64(await command.ExecuteScalarAsync(token)),
            CancellationToken.None);

    private object? External(string statement)
    {
        using var connection = new SqliteConnection(this.connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = statement;
        return command.ExecuteScalar();
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            try { TestSqlite.DeleteFile(this.path + suffix); }
            catch (IOException) { }
        }
        return ValueTask.CompletedTask;
    }
}
