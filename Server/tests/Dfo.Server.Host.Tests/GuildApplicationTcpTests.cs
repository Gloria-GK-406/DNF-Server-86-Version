using Dfo.Server.Testing;

namespace Dfo.Server.Host.Tests;

public sealed class GuildApplicationTcpTests
{
    [PvfFact]
    public async Task Guild_applications_push_live_to_reviewers_and_support_online_and_same_account_approvals()
    {
        await using var host = await EndToEndHostHarness.StartAsync();
        await host.VerifyGuildApplicationsAsync();
    }
}
