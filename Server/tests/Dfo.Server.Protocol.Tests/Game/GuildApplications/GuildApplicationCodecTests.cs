using System.Buffers.Binary;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Data.Guilds;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.GuildApplications;

namespace Dfo.Server.Protocol.Tests.Game.GuildApplications;

public sealed class GuildApplicationCodecTests
{
    [Fact]
    public void Captured_application_decodes_two_strict_length_prefixed_strings()
    {
        byte[] body = Convert.FromHexString("0C000000E6B58BE8AF95E5B7A5E4BC9A0400000031313131");
        var decoder = new GuildApplyDecoder();
        var request = Assert.IsType<GuildApplicationRequest>(decoder.Decode(GameMessageMetadata.Empty, body));
        Assert.True(request.Valid);
        Assert.Equal("测试工会", request.GuildName);
        Assert.Equal("1111", request.Message);
        Assert.False(Assert.IsType<GuildApplicationRequest>(
            decoder.Decode(GameMessageMetadata.Empty, [..body, 0])).Valid);
        body[4] = 0xFF;
        Assert.False(Assert.IsType<GuildApplicationRequest>(decoder.Decode(GameMessageMetadata.Empty, body)).Valid);
    }

    [Fact]
    public void Application_status_and_approval_match_their_distinct_envelopes()
    {
        var pending = new GuildPendingApplication(new(new(2), new(15), "Hi", DateTimeOffset.UnixEpoch), "Iris");
        var statusEncoder = new GuildApplicationStatusEncoder();
        var frame = Assert.Single(statusEncoder.Encode(new GuildApplicationStatusMessage(pending)));
        Assert.Equal(0, frame[0]);
        Assert.Equal(0x0134, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)));
        Assert.Equal("010200000004000000497269730200000048690000000000000000", Convert.ToHexString(frame[15..]));
        Assert.Equal("00", Convert.ToHexString(Assert.Single(statusEncoder.Encode(new GuildApplicationStatusMessage(null)))[15..]));

        var applyEncoder = new GuildApplyReplyEncoder();
        Assert.Equal("0102000000040000004972697302000000486900000000",
            Convert.ToHexString(Assert.Single(applyEncoder.Encode(new GuildApplyReply(pending)))[15..]));
        Assert.Equal("0015", Convert.ToHexString(Assert.Single(applyEncoder.Encode(new GuildApplyReply(Error: 0x15)))[15..]));
        Assert.Equal("0012", Convert.ToHexString(Assert.Single(applyEncoder.Encode(new GuildApplyReply(Error: 0x12)))[15..]));
        Assert.Equal("0017", Convert.ToHexString(Assert.Single(applyEncoder.Encode(new GuildApplyReply(Error: 0x17)))[15..]));
        Assert.Equal("009F", Convert.ToHexString(Assert.Single(applyEncoder.Encode(new GuildApplyReply(Error: 0x9F)))[15..]));

        var approveEncoder = new GuildApproveReplyEncoder();
        Assert.Equal("010F000000", Convert.ToHexString(Assert.Single(approveEncoder.Encode(new GuildApproveReply(15, true)))[15..]));
        Assert.Equal("00010F000000", Convert.ToHexString(Assert.Single(approveEncoder.Encode(new GuildApproveReply(15, false)))[15..]));
        Assert.Equal("00270F000000", Convert.ToHexString(Assert.Single(approveEncoder.Encode(new GuildApproveReply(15, false, 0x27)))[15..]));
    }

    [Fact]
    public void List_serializes_identity_and_clock_age_in_seconds_and_empty_clears_client_cache()
    {
        var clock = new ApplicationClock();
        var encoder = new GuildApplicationListReplyEncoder(clock);
        var application = new GuildApplication(new(2), new(15), "Hi", DateTimeOffset.UnixEpoch);
        var frame = Assert.Single(encoder.Encode(new GuildApplicationListReply([new(application, "Applicant"u8.ToArray(), 2, 3, 30)])));
        Assert.Equal(1, frame[0]);
        Assert.Equal(0x0160, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)));
        Assert.Equal("01010000000F000000090000004170706C6963616E7402031E0002000000486980510100",
            Convert.ToHexString(frame[15..]));
        Assert.Equal("0100000000", Convert.ToHexString(Assert.Single(encoder.Encode(new GuildApplicationListReply([])))[15..]));
        Assert.Equal("0000", Convert.ToHexString(Assert.Single(encoder.Encode(new GuildApplicationListReply()))[15..]));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Queue_changed_contract_lives_at_game_endpoint_and_composes_empty_and_notice_frames()
    {
        Assert.Equal("Dfo.Server.Protocol.Game", typeof(GuildApplicationQueueChanged).Namespace);

        var handler = new GuildApplicationQueueChangedHandler();
        var recipient = new NotificationRecipient(new(1), new("conn-1"));
        var emptyMessages = await handler.ComposeAsync(recipient, new GuildApplicationQueueChanged([]), CancellationToken.None);
        var emptyReply = Assert.IsType<GuildApplicationListReply>(Assert.Single(emptyMessages));
        Assert.NotNull(emptyReply.Entries);
        Assert.Empty(emptyReply.Entries);
        var encoder = new GuildApplicationListReplyEncoder(new ApplicationClock());
        Assert.Equal("0100000000", Convert.ToHexString(Assert.Single(encoder.Encode(emptyReply))[15..]));

        var entry = new GuildApplicationEntry(
            new GuildApplication(new(2), new(15), "Hi", DateTimeOffset.UnixEpoch), "Applicant"u8.ToArray(), 2, 3, 30);
        var noticeMessages = await handler.ComposeAsync(
            recipient, new GuildApplicationQueueChanged([entry], "收到一条新的公会入会申请。"), CancellationToken.None);
        Assert.Equal(2, noticeMessages.Count);
        var listReply = Assert.IsType<GuildApplicationListReply>(noticeMessages[0]);
        Assert.Single(listReply.Entries!);
        var notice = Assert.IsType<GameServerNoticeMessage>(noticeMessages[1]);
        Assert.Equal("收到一条新的公会入会申请。", notice.Text);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Sibling_guild_slices_do_not_reference_guild_applications_for_queue_sync()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "86JP.Server.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        var gameRoot = Path.Combine(root.FullName, "src", "Dfo.Server.Protocol", "Game");

        string[] queueSyncFiles =
        [
            Path.Combine(gameRoot, "GuildRoster", "GameGuildRosterCommand.cs"),
            Path.Combine(gameRoot, "GuildRoster", "GuildRosterSlice.cs"),
            Path.Combine(gameRoot, "GuildManagement", "GuildManagementSlice.cs"),
            Path.Combine(gameRoot, "GuildManagement", "GuildLeadershipTransferSlice.cs"),
            Path.Combine(gameRoot, "GuildRankAssignment", "GuildRankAssignmentSlice.cs"),
        ];
        foreach (var file in queueSyncFiles)
        {
            var source = File.ReadAllText(file);
            Assert.DoesNotContain("Dfo.Server.Protocol.Game.GuildApplications", source, StringComparison.Ordinal);
            Assert.DoesNotContain("GuildApplicationListReply", source, StringComparison.Ordinal);
        }

        var applicationsRoot = Path.Combine(gameRoot, "GuildApplications") + Path.DirectorySeparatorChar;
        foreach (var file in Directory.EnumerateFiles(gameRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (file.StartsWith(applicationsRoot, StringComparison.OrdinalIgnoreCase))
                continue;
            Assert.DoesNotContain("GuildApplicationListReply", File.ReadAllText(file), StringComparison.Ordinal);
        }
    }

    private sealed class ApplicationClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddDays(1);
    }
}
