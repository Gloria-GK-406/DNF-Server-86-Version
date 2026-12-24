using Dfo.Server.Application.Guilds;
using Dfo.Server.Data.Guilds;

namespace Dfo.Server.Application.Tests.Guilds;

[Trait("Category", "Unit")]
public sealed class GuildRankRuleTests
{
    [Theory]
    [InlineData(true, GuildRankSettings.Member, true)]
    [InlineData(false, GuildRankSettings.ViceLeader, true)]
    [InlineData(false, 3, true)]
    [InlineData(false, GuildRankSettings.Member, false)]
    [InlineData(false, GuildRankSettings.LastRank, false)]
    [InlineData(false, 0, false)]
    public void Warehouse_transfers_use_the_members_effective_rank(bool leader, byte storedRank, bool allowed)
    {
        var member = new GuildMember(new(1), new(2), leader, DateTimeOffset.UnixEpoch, MemberRank: storedRank);
        Assert.Equal(allowed, GuildRankRuleService.CanTransferWarehouseItems(member));
    }

    [Fact]
    public void Effective_ranks_preserve_leader_review_permission_even_when_override_omits_it()
    {
        var ranks = GuildRankRuleService.EffectiveRanks(
        [
            new(GuildRankSettings.Leader, 0u, "团长"),
            new(GuildRankSettings.ViceLeader, GuildRankSettings.ReviewApplicationsPermission, "副团长"),
        ]);

        Assert.Equal("团长", ranks[GuildRankSettings.Leader].Name);
        Assert.Equal(GuildRankSettings.LeaderDefaultPermissions, ranks[GuildRankSettings.Leader].PermissionMask);
        Assert.True((ranks[GuildRankSettings.Leader].PermissionMask & GuildRankSettings.ReviewApplicationsPermission) != 0);
        Assert.Equal(GuildRankSettings.ReviewApplicationsPermission, ranks[GuildRankSettings.ViceLeader].PermissionMask);
        Assert.Equal("副团长", ranks[GuildRankSettings.ViceLeader].Name);

        var leader = new GuildMember(new(1), new(10), true, DateTimeOffset.UnixEpoch);
        var vice = new GuildMember(new(1), new(11), false, DateTimeOffset.UnixEpoch, MemberRank: GuildRankSettings.ViceLeader);
        var member = new GuildMember(new(1), new(12), false, DateTimeOffset.UnixEpoch, MemberRank: GuildRankSettings.Member);
        Assert.True(GuildRankRuleService.CanReviewApplications(leader, ranks));
        Assert.True(GuildRankRuleService.CanReviewApplications(vice, ranks));
        Assert.False(GuildRankRuleService.CanReviewApplications(member, ranks));
    }
}
