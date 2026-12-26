using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dfo.Server.Abstractions.Authentication;
using Dfo.Server.Abstractions.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Host.Tests;

public sealed class GatePasswordTests
{
    private const string LoginId = "password-test-player";
    private const string Original = "synthetic-original";
    private const string Next = "新密码1234😀";

    [Fact]
    public async Task ChangeChecksOldCredentialAndPublishesOnlyTheNewCredentialBeforeReturning()
    {
        var launcher = LauncherHost.Create();
        var calls = new GameplayCallLog();
        await using var host = await StartAsync(launcher, calls);
        using var http = launcher.Client();
        await RegisterAsync(http);
        calls.Clear();

        using var wrong = await ChangeAsync(http, LoginId, "wrong-secret", Next);
        using var missing = await ChangeAsync(http, "unknown-player", "wrong-secret", Next);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(wrong.StatusCode, missing.StatusCode);
        Assert.Empty(wrong.Headers.WwwAuthenticate);
        Assert.Empty(missing.Headers.WwwAuthenticate);
        Assert.Equal("invalid_credentials", GateProbe.Code(await wrong.Content.ReadAsStringAsync()));
        Assert.Equal(await wrong.Content.ReadAsByteArrayAsync(), await missing.Content.ReadAsByteArrayAsync());
        Assert.Single(calls.Of(nameof(IPasswordCredentialRuleService.VerifyDummy)));
        Assert.Empty(calls.Of(nameof(IPasswordCredentialRuleService.Hash)));
        Assert.Empty(calls.Of(nameof(IAuthenticationPersistence.TryReplaceCredentialAsync)));

        using var changed = await ChangeAsync(http, LoginId, Original, Next);
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Empty(await changed.Content.ReadAsByteArrayAsync());
        Assert.Single(calls.Of(nameof(IPasswordCredentialRuleService.Hash)));
        Assert.Equal(2, calls.Of(nameof(IPasswordCredentialRuleService.Verify)).Count);
        Assert.All(calls.Calls.Where(call => call.Service == nameof(IPasswordCredentialRuleService)),
            call => Assert.False(call.OnExecutor));
        CredentialEntryHttpTests.AssertCmd(Assert.Single(calls.Of(nameof(IAuthenticationPersistence.TryReplaceCredentialAsync))),
            GameplayCallSource.Http, "http:POST /api/gate/v1/password");

        await AssertLoginAsync(http, Original, HttpStatusCode.Unauthorized);
        await AssertLoginAsync(http, Next, HttpStatusCode.OK);
        var stored = Assert.Single(await host.ReadAsync("SELECT password_hash FROM accounts;"));
        Assert.StartsWith("dfo-identity-v3:", stored);
        var logs = string.Join('\n', host.Logs.Messages);
        foreach (var value in new[] { LoginId, Original, Next, "wrong-secret", launcher.Token, stored })
            Assert.DoesNotContain(value, logs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FieldErrorsAndOversizedBodiesLeaveTheOriginalPasswordIntact()
    {
        var launcher = LauncherHost.Create();
        var calls = new GameplayCallLog();
        await using var host = await StartAsync(launcher, calls);
        using var http = launcher.Client();
        await RegisterAsync(http);
        calls.Clear();

        using var empty = await http.PostAsJsonAsync(GateProbe.Password, new { });
        var fields = await ErrorsAsync(empty);
        Assert.Equal(["loginId", "newPassword", "oldPassword"], fields.EnumerateObject().Select(p => p.Name).Order());
        foreach (var invalid in new[] { "123456😀", "12345678\0", new string('x', 129) })
        {
            using var registration = await http.PostAsJsonAsync(GateProbe.Register, new { loginId = LoginId, password = invalid });
            using var change = await ChangeAsync(http, LoginId, Original, invalid);
            Assert.Equal((await ErrorsAsync(registration)).GetProperty("password").GetString(),
                (await ErrorsAsync(change)).GetProperty("newPassword").GetString());
        }

        var json = JsonSerializer.Serialize(new { loginId = LoginId, oldPassword = Original, newPassword = Next });
        foreach (var chunked in new[] { false, true })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, GateProbe.Password)
            {
                Content = new StringContent(json.PadRight(8193), Encoding.UTF8, "application/json"),
            };
            request.Headers.TransferEncodingChunked = chunked;
            using var response = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("invalid_request", GateProbe.Code(await response.Content.ReadAsStringAsync()));
        }
        Assert.Empty(calls.Of(nameof(IAuthenticationPersistence.FindAsync)));
        await AssertLoginAsync(http, Original, HttpStatusCode.OK);
        using var boundary = await http.PostAsync(GateProbe.Password,
            new StringContent(json.PadRight(8192), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.NoContent, boundary.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACommittedChangeRejectsAnEarlierVerificationForEitherChangeOrLogin(bool login)
    {
        var launcher = LauncherHost.Create();
        var calls = new GameplayCallLog();
        await using var host = await StartAsync(launcher, calls);
        using var http = launcher.Client();
        await RegisterAsync(http);

        // Hold the first verified request outside the executor until the second commits.
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseAfter = login ? nameof(ILauncherCredentialReader.VerifyLoginAsync)
            : nameof(ILauncherCredentialReader.PreparePasswordChangeAsync);
        calls.After = async call =>
        {
            if (call.Method == pauseAfter && entered.TrySetResult())
                await release.Task.WaitAsync(TimeSpan.FromSeconds(30));
        };
        const string stale = "synthetic-stale";
        var first = login
            ? http.PostAsJsonAsync(GateProbe.Login, new { loginId = LoginId, password = Original })
            : ChangeAsync(http, LoginId, Original, stale);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            using var winner = await ChangeAsync(http, LoginId, Original, Next);
            Assert.Equal(HttpStatusCode.NoContent, winner.StatusCode);
        }
        finally { release.TrySetResult(); }

        using var rejected = await first;
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Equal("invalid_credentials", GateProbe.Code(await rejected.Content.ReadAsStringAsync()));
        await AssertLoginAsync(http, stale, HttpStatusCode.Unauthorized);
        await AssertLoginAsync(http, Next, HttpStatusCode.OK);
    }

    private static Task<GmTestHost> StartAsync(LauncherHost launcher, GameplayCallLog calls)
    {
        launcher.Settings["Database:ResidentConnections"] = "true";
        return GmTestHost.StartAsync(directory: launcher.Directory, configuration: launcher.Settings,
            configureServices: services =>
            {
                calls.Decorate<IPasswordCredentialRuleService>(services);
                calls.Decorate<IAuthenticationPersistence>(services);
                calls.Decorate<ILauncherCredentialReader>(services);
            });
    }

    private static async Task RegisterAsync(HttpClient http)
    {
        using var response = await http.PostAsJsonAsync(GateProbe.Register, new { loginId = LoginId, password = Original });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static Task<HttpResponseMessage> ChangeAsync(HttpClient http, string loginId, string oldPassword, string newPassword) =>
        http.PostAsJsonAsync(GateProbe.Password, new { loginId, oldPassword, newPassword });

    private static async Task<JsonElement> ErrorsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_request", error.GetProperty("code").GetString());
        return error.GetProperty("fieldErrors");
    }

    private static async Task AssertLoginAsync(HttpClient http, string password, HttpStatusCode expected)
    {
        using var response = await http.PostAsJsonAsync(GateProbe.Login, new { loginId = LoginId, password });
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.Unauthorized)
            Assert.Equal("invalid_credentials", GateProbe.Code(await response.Content.ReadAsStringAsync()));
    }
}
