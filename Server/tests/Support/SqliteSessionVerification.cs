global using TestSqlite = Dfo.Server.Testing.SqliteSessionVerification;
using System.Runtime.CompilerServices;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Persistence;
using Dfo.Server.Persistence.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dfo.Server.Testing;

/// <summary>Shared by the three suites. Explicit connection policies always win.</summary>
internal static class SqliteSessionVerification
{
    private static bool enabled;
    private static readonly AsyncLocal<bool> native = new();

    // A deliberate deferred FK violation tests the caller's native COMMIT failure path.
    // In a ledger this is a fatal failure of the entire batch, tested in a subprocess instead.
    public static IDisposable NativeCommit(bool required = true)
    {
        var previous = native.Value;
        native.Value |= required;
        return new Restore(previous);
    }

    private sealed class Restore(bool previous) : IDisposable
    {
        public void Dispose() => native.Value = previous;
    }

    [ModuleInitializer]
    internal static void Initialize() =>
        enabled = Environment.GetEnvironmentVariable("DFO_TEST_SQLITE_SESSION") == "1";

    public static void Configure(IServiceCollection services, IConfiguration configuration)
    {
        if (enabled && !native.Value && configuration["Database:ResidentConnections"] is null)
        {
            var path = Path.GetFullPath(configuration["Database:Path"] ?? "Data/dfo-server.db", AppContext.BaseDirectory);
            services.TryAddSingleton(sp => Open(path, sp.GetRequiredService<IDomainTransactionAccessor>()));
        }
        new PersistenceModule().ConfigureServices(services, configuration);
    }

    // Several table fixtures can open independent scopes over the same file. Only the first
    // owns the registration. SQLite participants find that ledger by connection string.
    public static SqliteDatabase Open(string path, IDomainTransactionAccessor transactions)
    {
        if (!enabled || native.Value) return new(path, transactions);
        var existing = SqliteResidentConnections.For(ConnectionString(path));
        if (existing is not null) Publish(existing.Ledger);
        return new(path, transactions, keepConnections: existing is null);
    }

    // Some fixtures run setup, several use cases and raw SQL assertions inside ONE executor job.
    // At the explicit handoff to another connection, flush settled work using the ledger barrier.
    // A still-open outer use case keeps its savepoint and remains invisible to that connection.
    public static SqliteConnection External(string connectionString)
    {
        var connection = new SqliteConnection(connectionString);
        BeforeExternalSql(connection);
        return connection;
    }

    public static void BeforeExternalSql(SqliteConnection connection)
    {
        if (connection.DataSource.Length != 0) BeforeIndependentRead(connection.DataSource);
    }

    public static void BeforeIndependentRead(string path)
    {
        if (enabled && GameplayJob.IsOnExecutor && SqliteResidentConnections.For(ConnectionString(path)) is { } resident)
            Publish(resident.Ledger);
    }

    // With concurrent sends, the completion of the command need not be the end of its batch.
    public static async Task WaitForCommitAsync(IServiceProvider services)
    {
        if (!enabled) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await services.GetRequiredService<SqliteDatabase>().WaitCommittedAsync(timeout.Token);
    }

    private static void Publish(SqliteLedger ledger)
    {
        if (GameplayJob.IsOnExecutor && !ledger.WhenVisible().IsCompleted)
            ledger.Complete(ledger.Enter(SqliteLedgerUse.Read), commit: true, durable: true);
    }

    private static string ConnectionString(string path) =>
        new SqliteConnectionStringBuilder { DataSource = Path.GetFullPath(path) }.ToString();

    public static void Release(string path)
    {
        if (!enabled) return;
        var key = ConnectionString(path);
        SqliteResidentConnections.For(key)?.Dispose();
        using var writer = new SqliteConnection(key);
        using var reader = new SqliteConnection(new SqliteConnectionStringBuilder(key) { Mode = SqliteOpenMode.ReadOnly }.ToString());
        SqliteConnection.ClearPool(writer);
        SqliteConnection.ClearPool(reader);
    }

    public static void DeleteFile(string path)
    {
        Release(path);
        File.Delete(path);
    }

    public static void DeleteDirectory(string path, bool recursive)
    {
        if (enabled && Directory.Exists(path))
            foreach (var file in Directory.EnumerateFiles(path))
                Release(file);
        Directory.Delete(path, recursive);
    }
}
