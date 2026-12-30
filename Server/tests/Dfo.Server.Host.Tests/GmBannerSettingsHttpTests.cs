using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Networking;
using System.Net;
using System.Net.Http.Json;
using Dfo.Server.Abstractions.Banners;
using Dfo.Server.Data.Banners;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Host.Tests;

public sealed class GmBannerSettingsHttpTests
{
    private const string Prefix = "/api/gm/v1/banner-settings";

    [Fact]
    public async Task Requires_all_permissions_csrf_and_known_keys()
    {
        await using var denied = await GmTestHost.StartAsync(permissions: "QueryPlayers,SendMail,GrantCera");
        var csrf = await GmCeraHttpTests.Login(denied);
        var change = new BannerChange(0, "master", false);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.Client.GetAsync(Prefix)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsync(Prefix, csrf, change)).StatusCode);
        await using var host = await GmTestHost.StartAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync(Prefix)).StatusCode);
        csrf = await GmCeraHttpTests.Login(host);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.PostAsync(Prefix, null, change)).StatusCode);
        foreach (var bad in new object[] { new { revision = 0, key = "master" }, change with { Key = "unknown" },
            change with { Revision = null }, new { revision = 0, key = "master", enabled = false, eventId = 2215 } })
            Assert.Equal(HttpStatusCode.BadRequest, (await host.PostAsync(Prefix, csrf, bad)).StatusCode);
        Assert.Empty(await host.ReadAsync("SELECT id FROM banner_settings"));
    }

    [Fact]
    public async Task Online_change_sends_only_the_committed_policy_and_is_searchable_in_audit()
    {
        RecordedOutbound outbound = null!;
        await using var host = await GmTestHost.StartAsync(configureServices: s => outbound = RecordedOutbound.AddTo(s));
        var csrf = await GmCeraHttpTests.Login(host);
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var user = await GmPlayerDirectoryHttpTests.ConnectAsync(host, 1, 21011);
        GmPlayerDirectoryHttpTests.Publish(host, user, 1, 1, 21011);
        outbound.CallMessages.Clear();
        using var result = await host.PostAsync(Prefix, csrf, new BannerChange(0, "cow-paradise", false));
        result.EnsureSuccessStatusCode();
        await host.Services.GetRequiredService<Dfo.Server.Application.DomainEvents.DomainEventDispatcher>().DrainOnceAsync();
        await host.Services.GetRequiredService<IGameplayQueue>().RunAsync(new GameplayWork(GameplayShardKey.World,
            GameplayCallChain.NewRoot(GameplayCallSource.Gm), "test:banner-settled", _ => ValueTask.CompletedTask), default);
        var message = Assert.Single(outbound.CallMessages);
        var registration = host.Services.GetServices<ServerMessageEncoderRegistration>().Single(r => r.MessageType == message.GetType());
        var encoder = (IServerMessageEncoder)host.Services.GetRequiredService(registration.EncoderType);
        var frame = Assert.Single(encoder.Encode(message));
        Assert.Equal("003F03", Convert.ToHexString(frame[..3]));
        Assert.Equal("42414E52FD070000474D493101000000", Convert.ToHexString(frame[15..]));
        var page = await host.Client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/gm/v1/audit?action=ChangeBannerSettings");
        Assert.Equal(1, page.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Master_preserves_individual_choices_conflicts_and_restarts()
    {
        var directory = GmTestHost.NewDirectory();
        await using (var host = await GmTestHost.StartAsync(directory: directory))
        {
            var csrf = await GmCeraHttpTests.Login(host);
            var initial = (await host.Client.GetFromJsonAsync<BannerSettingsView>(Prefix))!;
            Assert.Equal(0, initial.Revision);
            Assert.True(initial.Enabled);
            Assert.Equal(11, initial.Items.Select(i => i.Key).Distinct().Count());
            Assert.All(initial.Items, item => Assert.True(item.Enabled));
            var settings = host.Services.GetRequiredService<IBannerSettingsDomainService>();
            async Task Set(long revision, string key, bool enabled)
            {
                using var response = await host.PostAsync(Prefix, csrf, new BannerChange(revision, key, enabled));
                response.EnsureSuccessStatusCode();
            }
            await Set(0, "cow-paradise", false);
            Assert.Equal(HttpStatusCode.Conflict, (await host.PostAsync(Prefix, csrf, new BannerChange(0, "master", false))).StatusCode);
            await Set(1, "master", false);
            await Set(2, "premium-22", false);
            Assert.Equal(0, (await settings.CurrentAsync(default)).EffectiveMask);
            await Set(3, "master", true);
            await Set(4, "master", true);
            Assert.Equal(new[] { "4" }, await host.ReadAsync("SELECT count(*) FROM gm_audit WHERE action='ChangeBannerSettings'"));
        }
        await using var reopened = await GmTestHost.StartAsync(directory: directory);
        var policy = await reopened.Services.GetRequiredService<IBannerSettingsDomainService>().CurrentAsync(default);
        Assert.Equal(4, policy.Revision);
        Assert.Equal(BannerSettings.All & ~34, policy.EffectiveMask);
    }
}
