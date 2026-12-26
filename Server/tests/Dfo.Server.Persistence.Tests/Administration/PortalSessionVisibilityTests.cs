using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Administration;
using Dfo.Server.Data.PlayerPortal;
using Dfo.Server.Persistence.Administration;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.PlayerPortal;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Administration;

/// <summary>
/// The GM and player portal boundaries read sessions off the executor, so a login or logout that has been
/// answered must be visible to them although the ledger's batch is still open.
/// </summary>
public sealed class PortalSessionVisibilityTests : IAsyncDisposable
{
    private static readonly DateTimeOffset At = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
    private readonly string directory = Directory.CreateTempSubdirectory("dfo-portal-session-").FullName;
    private readonly DomainTransactionScope scope = TestRequired.TransactionScope();
    private readonly SqliteDatabase database;

    public PortalSessionVisibilityTests() =>
        this.database = new SqliteDatabase(Path.Combine(this.directory, "test.db"), this.scope, keepConnections: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReaderOffTheExecutorSeesALoginAndALogoutStillInTheLedger(bool player)
    {
        var (save, delete, find) = this.Sessions(player);

        Assert.True(await this.ReadWhileTheBatchIsOpenAsync(save, find, expectedOnExecutor: true));
        Assert.False(await this.ReadWhileTheBatchIsOpenAsync(delete, find, expectedOnExecutor: false));
    }

    public async ValueTask DisposeAsync()
    {
        await this.database.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(this.directory, true);
    }

    private (Func<Task> Save, Func<Task> Delete, Func<Task<bool>> Find) Sessions(bool player)
    {
        const string hash = "session-hash";
        if (player)
        {
            var portal = new SqlitePlayerPortalPersistence(this.database);
            return (() => portal.SaveSessionAsync(new PlayerPortalSession(hash, 7, At, At.AddHours(1)), default).AsTask(),
                () => portal.DeleteSessionAsync(hash, default).AsTask(),
                async () => await portal.FindSessionAsync(hash, default) is not null);
        }
        var gm = new SqliteGmAdministrationPersistence(this.database);
        return (() => gm.SaveSessionAsync(new GmSession(hash, 1, At.AddHours(1)), default).AsTask(),
            () => gm.DeleteSessionAsync(hash, default).AsTask(),
            async () => await gm.FindSessionAsync(hash, default) is not null);
    }

    private async Task<bool> ReadWhileTheBatchIsOpenAsync(Func<Task> write, Func<Task<bool>> find, bool expectedOnExecutor)
    {
        Task<bool>? outside = null;
        await TestGameplay.RunAsync(async () =>
        {
            await using (var transaction = this.scope.Begin())
            {
                await write();
                await transaction.CommitAsync(default);
            }
            // The job itself must not wait for the batch it is holding open.
            Assert.Equal(expectedOnExecutor, await find().WaitAsync(TimeSpan.FromSeconds(5)));
            outside = GameplayJob.RunDetached(find);
            // Gives a reader that does not wait the time to answer from the last committed batch.
            await Task.WhenAny(outside, Task.Delay(200));
        });
        return await Assert.IsAssignableFrom<Task<bool>>(outside).WaitAsync(TimeSpan.FromSeconds(15));
    }
}
