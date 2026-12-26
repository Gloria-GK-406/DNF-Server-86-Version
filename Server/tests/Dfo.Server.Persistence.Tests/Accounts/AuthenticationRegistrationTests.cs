using Dfo.Server.Abstractions.Authentication;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;
using Dfo.Server.Application.Authentication;
using Dfo.Server.Data.Authentication;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Accounts;

public sealed class AuthenticationRegistrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalLoginSeesRegistrationOrRehashStillInTheLedger(bool rehash)
    {
        using var fixture = new AuthenticationFixture(settings: new() { ["Database:ResidentConnections"] = "true" });
        if (rehash) await fixture.Seed("player", "old");
        var record = new PasswordCredentialService(100).Hash("same password");
        var reader = fixture.Services.GetRequiredService<ILauncherCredentialReader>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var verification = await TestGameplay.RunAsync(fixture.Services, async () =>
        {
            await using (var lease = fixture.Scope.Begin())
            {
                if (rehash)
                {
                    var account = Assert.IsType<AccountRecord>(await fixture.Store.FindAsync("player", timeout.Token));
                    Assert.True(await fixture.Store.TryReplaceCredentialAsync(account.AccountId, "old", record, timeout.Token));
                }
                else
                    Assert.NotNull(await fixture.Store.TryCreateAsync("player", record, timeout.Token));
                await lease.CommitAsync(timeout.Token);
            }

            // Only this job can see the new record until it releases the ledger.
            Assert.Equal(record, (await fixture.Store.FindAsync("player", timeout.Token))?.PasswordHash);
            Assert.NotEqual(record, await fixture.Scalar("SELECT password_hash FROM accounts WHERE m_id='player'"));
            return GameplayJob.RunDetached(() => reader.VerifyLoginAsync("player", "same password", timeout.Token).AsTask());
        });

        Assert.Equal(AuthenticationStatus.Success, (await verification).Status);
    }

    [Fact]
    public async Task CancellingOneCredentialReadLeavesTheBatchAvailableToOthers()
    {
        using var fixture = new AuthenticationFixture(settings: new() { ["Database:ResidentConnections"] = "true" });
        await TestGameplay.RunAsync(fixture.Services, async () =>
        {
            await using (var lease = fixture.Scope.Begin())
            {
                Assert.NotNull(await fixture.Store.TryCreateAsync("player", "record", default));
                await lease.CommitAsync(default);
            }
            using var request = new CancellationTokenSource();
            var read = GameplayJob.RunDetached(() => fixture.Store.FindAsync("player", request.Token).AsTask());
            Assert.False(read.IsCompleted);
            request.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5)));
        });
        Assert.Equal("record", (await fixture.Store.FindAsync("player", default))?.PasswordHash);
    }

    [Fact]
    public async Task RegistrationPersistsDistinctModernRecordsAndOnlyOneConcurrentDuplicateWins()
    {
        using var fixture = new AuthenticationFixture();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
            await fixture.RegisterAsync("player", "same password"))));
        Assert.Single(results, result => result.Status == AuthenticationStatus.Success);
        Assert.Equal(5, results.Count(result => result.Status == AuthenticationStatus.AccountExists));
        Assert.Equal(AuthenticationStatus.Success, (await fixture.RegisterAsync("second", "same password")).Status);
        var first = await fixture.Store.FindAsync("player", default);
        var second = await fixture.Store.FindAsync("second", default);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.StartsWith(PasswordCredentialService.Scheme, first.PasswordHash);
        Assert.NotEqual(first.PasswordHash, second.PasswordHash);
        Assert.Equal(2L, await fixture.Scalar("SELECT COUNT(*) FROM accounts"));
        Assert.Equal(
            0L,
            await fixture.Scalar(
                "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='login_tickets'"));
        await using var reopened = new SqliteConnection($"Data Source={fixture.DatabasePath};Pooling=False");
        await reopened.OpenAsync();
        using var query = reopened.CreateCommand();
        query.CommandText = "SELECT account_id FROM accounts WHERE m_id='player'";
        Assert.Equal((long)first.AccountId.Value, await query.ExecuteScalarAsync());
    }
}
