using System.Buffers.Binary;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using Dfo.Server.Data.Guilds;

namespace Dfo.Server.Host.Tests;

internal sealed partial class EndToEndHostHarness
{
    public async Task VerifyGuildApplicationsAsync()
    {
        const string guildName = "最后四人帮";
        const string leaderLogin = "guild-app-leader";
        using var leaderAccount = await OpenGuildApplicationPlayerAsync(leaderLogin, register: true);
        using var viceAccount = await OpenGuildApplicationPlayerAsync("guild-app-vice", register: true);
        using var outsiderAccount = await OpenGuildApplicationPlayerAsync("guild-app-outsider", register: true);
        var leaderStream = leaderAccount.GetStream();
        var viceStream = viceAccount.GetStream();
        var outsiderStream = outsiderAccount.GetStream();

        // Create the alt BEFORE the leader on the same account so the alt gets a lower character_id.
        await CreateGuildFixtureCharactersAsync(leaderStream, "SameAcctAlt", "GuildLeader");
        await CreateGuildFixtureCharactersAsync(viceStream, "ViceMember");
        await CreateGuildFixtureCharactersAsync(outsiderStream, "OutsiderApp");
        var ids = await SeedGuildApplicationFixtureAsync(guildName);
        Assert.True(ids.AltId < ids.LeaderId);

        await SelectGuildFixtureCharacterAsync(leaderStream, index: 1, sequence: 3);
        await SelectGuildFixtureCharacterAsync(viceStream, index: 0, sequence: 2);
        await SelectGuildFixtureCharacterAsync(outsiderStream, index: 0, sequence: 2);

        // 0x0153 must expose ReviewApplicationsPermission (bit 1) for rank 1 even with a legacy 0-mask override row.
        await leaderStream.WriteAsync(EncodeGameClientFrame(1, 0x0153, [], sequence: 4), timeout.Token);
        Assert.Equal(new byte[] { GuildRankSettings.Leader }, (await ReadUntilAsync(leaderStream, 0, 0x007F)).Body);
        var infoBody = (await ReadUntilAsync(leaderStream, 0, 0x0046)).Body;
        Assert.True((ReadLeaderPermissionMaskFromGuildInfo(infoBody) & GuildRankSettings.ReviewApplicationsPermission) != 0);

        // Error codes on 0x015C must match A21 0111C880 switch cases (0x15 not found, 0x12 already member, 0x17 pending).
        await outsiderStream.WriteAsync(EncodeGameClientFrame(1, 0x015C, EncodeUtf8DStrings("不存在的公会", "hi"), sequence: 3), timeout.Token);
        Assert.Equal(new byte[] { 0, 0x15 }, (await ReadUntilAsync(outsiderStream, 1, 0x015C)).Body);
        await viceStream.WriteAsync(EncodeGameClientFrame(1, 0x015C, EncodeUtf8DStrings(guildName, "hi"), sequence: 3), timeout.Token);
        Assert.Equal(new byte[] { 0, 0x12 }, (await ReadUntilAsync(viceStream, 1, 0x015C)).Body);

        // Non-reviewing member querying 0x0160 receives an empty accepted list (01 + count 0) to clear A21's static cache.
        await viceStream.WriteAsync(EncodeGameClientFrame(1, 0x0160, [], sequence: 4), timeout.Token);
        Assert.Equal(new byte[] { 1, 0, 0, 0, 0 }, (await ReadUntilAsync(viceStream, 1, 0x0160)).Body);

        // Online outsider applies: leader must receive live pushed 0x0160 without re-opening the guild window.
        await outsiderStream.WriteAsync(EncodeGameClientFrame(1, 0x015C, EncodeUtf8DStrings(guildName, "请通过"), sequence: 4), timeout.Token);
        await outsiderStream.WriteAsync(EncodeGameClientFrame(1, 0x016D, [], sequence: 5), timeout.Token);
        Assert.Equal((byte)1, (await ReadUntilAsync(outsiderStream, 1, 0x015C)).Body[0]);
        var pendingStatus = (await ReadUntilAsync(outsiderStream, 0, 0x0134)).Body;
        Assert.Equal((byte)1, pendingStatus[0]);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(pendingStatus.AsSpan(1)));

        var leaderPushed = ParseGuildApplications((await ReadUntilAsync(leaderStream, 1, 0x0160)).Body);
        var pushedOutsider = Assert.Single(leaderPushed);
        Assert.Equal((uint)ids.OutsiderId, pushedOutsider.CharacterId);
        Assert.Equal("OutsiderApp", pushedOutsider.Name);
        Assert.Equal("请通过", pushedOutsider.Message);

        // Duplicate apply returns 0x17 instead of 0x9F.
        await outsiderStream.WriteAsync(EncodeGameClientFrame(1, 0x015C, EncodeUtf8DStrings(guildName, "again"), sequence: 6), timeout.Token);
        Assert.Equal(new byte[] { 0, 0x17 }, (await ReadUntilAsync(outsiderStream, 1, 0x015C)).Body);

        // Granting ReviewApplicationsPermission to rank 2 via 0x02EB pushes 0x0160 immediately to online vice leader.
        var permBody = new byte[5];
        permBody[0] = GuildRankSettings.ViceLeader;
        BinaryPrimitives.WriteUInt32LittleEndian(permBody.AsSpan(1), GuildRankSettings.ReviewApplicationsPermission);
        await leaderStream.WriteAsync(EncodeGameClientFrame(1, 0x02EB, permBody, sequence: 5), timeout.Token);
        Assert.Equal(new byte[] { 1 }, (await ReadUntilAsync(leaderStream, 1, 0x02EB)).Body);
        var leaderSynced = ParseGuildApplications((await ReadUntilAsync(leaderStream, 1, 0x0160)).Body);
        Assert.Single(leaderSynced, row => row.CharacterId == (uint)ids.OutsiderId);
        var vicePushed = ParseGuildApplications((await ReadUntilAsync(viceStream, 1, 0x0160)).Body);
        Assert.Single(vicePushed, row => row.CharacterId == (uint)ids.OutsiderId);

        // Canceling via 0x015D clears both online reviewers' 0x0160 lists immediately.
        await outsiderStream.WriteAsync(EncodeGameClientFrame(1, 0x015D, BitConverter.GetBytes(1u), sequence: 7), timeout.Token);
        await outsiderStream.WriteAsync(EncodeGameClientFrame(1, 0x016D, [], sequence: 8), timeout.Token);
        Assert.Equal(new byte[] { 0 }, (await ReadUntilAsync(outsiderStream, 0, 0x0134)).Body);
        Assert.Empty(ParseGuildApplications((await ReadUntilAsync(leaderStream, 1, 0x0160)).Body));
        Assert.Empty(ParseGuildApplications((await ReadUntilAsync(viceStream, 1, 0x0160)).Body));

        // Re-apply and reject via vice leader: both reviewers clear and applicant receives NOTI 0x0134(0).
        await outsiderStream.WriteAsync(EncodeGameClientFrame(1, 0x015C, EncodeUtf8DStrings(guildName, "二次申请"), sequence: 9), timeout.Token);
        Assert.Equal((byte)1, (await ReadUntilAsync(outsiderStream, 1, 0x015C)).Body[0]);
        Assert.Single(ParseGuildApplications((await ReadUntilAsync(leaderStream, 1, 0x0160)).Body));
        Assert.Single(ParseGuildApplications((await ReadUntilAsync(viceStream, 1, 0x0160)).Body));

        await viceStream.WriteAsync(EncodeGameClientFrame(1, 0x015F, BitConverter.GetBytes((uint)ids.OutsiderId), sequence: 5), timeout.Token);
        Assert.Empty(ParseGuildApplications((await ReadUntilAsync(viceStream, 1, 0x0160)).Body));
        Assert.Empty(ParseGuildApplications((await ReadUntilAsync(leaderStream, 1, 0x0160)).Body));
        Assert.Equal(new byte[] { 0 }, (await ReadUntilAsync(outsiderStream, 0, 0x0134)).Body);

        // Re-apply and approve online outsider via leader: verify UserStateRefresh precedes NOTI 0x007F and failure reason code != 0.
        await outsiderStream.WriteAsync(EncodeGameClientFrame(1, 0x015C, EncodeUtf8DStrings(guildName, "正式入会"), sequence: 10), timeout.Token);
        Assert.Equal((byte)1, (await ReadUntilAsync(outsiderStream, 1, 0x015C)).Body[0]);
        Assert.Single(ParseGuildApplications((await ReadUntilAsync(leaderStream, 1, 0x0160)).Body));
        Assert.Single(ParseGuildApplications((await ReadUntilAsync(viceStream, 1, 0x0160)).Body));

        await leaderStream.WriteAsync(EncodeGameClientFrame(1, 0x015E, BitConverter.GetBytes((uint)ids.OutsiderId), sequence: 6), timeout.Token);
        Assert.Equal([1, .. BitConverter.GetBytes((uint)ids.OutsiderId)], (await ReadUntilAsync(leaderStream, 1, 0x015E)).Body);
        Assert.Empty(ParseGuildApplications((await ReadUntilAsync(leaderStream, 1, 0x0160)).Body));
        Assert.Empty(ParseGuildApplications((await ReadUntilAsync(viceStream, 1, 0x0160)).Body));

        var outsiderJoinFrames = await ReadFramesUntilAsync(outsiderStream, 1, 0x008C);
        var userStateIndex = outsiderJoinFrames.FindIndex(f => f.Command == 0 && f.Type == 0x0002);
        var memberInfoIndex = outsiderJoinFrames.FindIndex(f => f.Command == 0 && f.Type == 0x007F);
        var pendingClearedIndex = outsiderJoinFrames.FindIndex(f => f.Command == 0 && f.Type == 0x0134);
        var guildInfoIndex = outsiderJoinFrames.FindIndex(f => f.Command == 0 && f.Type == 0x0046);
        Assert.True(userStateIndex >= 0 && memberInfoIndex > userStateIndex,
            $"Expected UserStateRefresh (0x0002) before GuildMemberInfo (0x007F), saw indices {userStateIndex} and {memberInfoIndex}.");
        Assert.True(pendingClearedIndex > memberInfoIndex && guildInfoIndex > pendingClearedIndex);
        Assert.Equal(new byte[] { GuildRankSettings.Member }, outsiderJoinFrames[memberInfoIndex].Body);
        Assert.Equal(new byte[] { 0 }, outsiderJoinFrames[pendingClearedIndex].Body);

        // Re-approving a non-pending applicant returns a valid A21 error code (0x01), never 0x00.
        await leaderStream.WriteAsync(EncodeGameClientFrame(1, 0x015E, BitConverter.GetBytes((uint)ids.OutsiderId), sequence: 7), timeout.Token);
        Assert.Equal([0, 0x01, .. BitConverter.GetBytes((uint)ids.OutsiderId)], (await ReadUntilAsync(leaderStream, 1, 0x015E)).Body);

        // Same-account different-character flow: leader exits, lower-ID alt on the same account applies, leader returns and approves.
        await ExitGuildFixtureAsync(leaderStream, 8);

        using (var altClient = await OpenGuildApplicationPlayerAsync(leaderLogin, register: false))
        {
            var altStream = altClient.GetStream();
            await SelectGuildFixtureCharacterAsync(altStream, index: 0, sequence: 1);

            await altStream.WriteAsync(EncodeGameClientFrame(1, 0x02E7, [], sequence: 2), timeout.Token);
            var accountGuilds = (await ReadUntilAsync(altStream, 1, 0x02E7)).Body;
            Assert.Equal((byte)1, accountGuilds[0]);
            Assert.Equal((byte)1, accountGuilds[1]);

            await altStream.WriteAsync(EncodeGameClientFrame(1, 0x015C, EncodeUtf8DStrings(guildName, "同账号小号"), sequence: 3), timeout.Token);
            await altStream.WriteAsync(EncodeGameClientFrame(1, 0x016D, [], sequence: 4), timeout.Token);
            Assert.Equal((byte)1, (await ReadUntilAsync(altStream, 1, 0x015C)).Body[0]);
            Assert.Equal((byte)1, (await ReadUntilAsync(altStream, 0, 0x0134)).Body[0]);
            // Online vice leader also receives the same-account alt's application live.
            var viceSawAlt = Assert.Single(ParseGuildApplications((await ReadUntilAsync(viceStream, 1, 0x0160)).Body));
            Assert.Equal((uint)ids.AltId, viceSawAlt.CharacterId);
            await ExitGuildFixtureAsync(altStream, 5);
        }

        using (var leaderReturned = await OpenGuildApplicationPlayerAsync(leaderLogin, register: false))
        {
            var returnedStream = leaderReturned.GetStream();
            await SelectGuildFixtureCharacterAsync(returnedStream, index: 1, sequence: 1);

            // Clicking Tab-2 refresh (0x0043) must deliver NOTI 0x007F -> CMD 0x0043 -> CMD 0x0160 via queue notification.
            await returnedStream.WriteAsync(EncodeGameClientFrame(1, 0x0043, [], sequence: 2), timeout.Token);
            var refreshFrames = await ReadFramesUntilAsync(returnedStream, 1, 0x0160);
            var refreshMemberIndex = refreshFrames.FindIndex(f => f.Command == 0 && f.Type == 0x007F);
            var refreshRosterIndex = refreshFrames.FindIndex(f => f.Command == 1 && f.Type == 0x0043);
            var refreshAppsIndex = refreshFrames.FindIndex(f => f.Command == 1 && f.Type == 0x0160);
            Assert.True(refreshMemberIndex >= 0 && refreshRosterIndex > refreshMemberIndex && refreshAppsIndex > refreshRosterIndex,
                $"Expected 0x007F -> 0x0043 -> 0x0160 order, saw indices {refreshMemberIndex}, {refreshRosterIndex}, {refreshAppsIndex}.");
            var refreshedApps = ParseGuildApplications(refreshFrames[refreshAppsIndex].Body);
            var altApp = Assert.Single(refreshedApps);
            Assert.Equal((uint)ids.AltId, altApp.CharacterId);
            Assert.Equal("SameAcctAlt", altApp.Name);
            Assert.Equal("同账号小号", altApp.Message);

            // Leader approves the offline same-account alt.
            await returnedStream.WriteAsync(EncodeGameClientFrame(1, 0x015E, BitConverter.GetBytes((uint)ids.AltId), sequence: 3), timeout.Token);
            Assert.Equal([1, .. BitConverter.GetBytes((uint)ids.AltId)], (await ReadUntilAsync(returnedStream, 1, 0x015E)).Body);
            Assert.Empty(ParseGuildApplications((await ReadUntilAsync(returnedStream, 1, 0x0160)).Body));
            Assert.Empty(ParseGuildApplications((await ReadUntilAsync(viceStream, 1, 0x0160)).Body));
            var rosterAfterAltJoin = ParseGuildRoster((await ReadUntilAsync(returnedStream, 1, 0x008C)).Body, all: true);
            Assert.Equal(4, rosterAfterAltJoin.Count);
            var leaderRow = Assert.Single(rosterAfterAltJoin, r => r.Name == "GuildLeader");
            var altRow = Assert.Single(rosterAfterAltJoin, r => r.Name == "SameAcctAlt");
            Assert.Equal(leaderRow.AccountId, altRow.AccountId);
            Assert.Equal(GuildRankSettings.Leader, leaderRow.Rank);
            Assert.Equal(GuildRankSettings.Member, altRow.Rank);
            // Leader stays default representative even though SameAcctAlt has a lower character_id.
            Assert.True(leaderRow.IsRepresentative);
            Assert.False(altRow.IsRepresentative);

            // Explicit representative switch (0x0329) to SameAcctAlt overrides default and persists.
            await VerifyRepresentativeReplyAsync(returnedStream, 4, EncodeDStrings("SameAcctAlt"), [1]);
            var switchedRoster = ParseGuildRoster(await RequestGuildFixtureRosterAsync(returnedStream, 0x008C, 5), all: true);
            // Reviewer refreshing roster when no applications remain still receives an accepted empty 0x0160 after 0x008C.
            Assert.Equal(new byte[] { 1, 0, 0, 0, 0 }, (await ReadUntilAsync(returnedStream, 1, 0x0160)).Body);
            Assert.False(Assert.Single(switchedRoster, r => r.Name == "GuildLeader").IsRepresentative);
            Assert.True(Assert.Single(switchedRoster, r => r.Name == "SameAcctAlt").IsRepresentative);
            await ExitGuildFixtureAsync(returnedStream, 6);
        }

        // Same-account alt logs back in: member rank, cleared pending status, empty 0x0160 cache clear, grouped roster.
        using (var altRejoined = await OpenGuildApplicationPlayerAsync(leaderLogin, register: false))
        {
            var altStream = altRejoined.GetStream();
            await SelectGuildFixtureCharacterAsync(altStream, index: 0, sequence: 1);
            await altStream.WriteAsync(EncodeGameClientFrame(1, 0x016D, [], sequence: 2), timeout.Token);
            Assert.Equal(new byte[] { 0 }, (await ReadUntilAsync(altStream, 0, 0x0134)).Body);
            await altStream.WriteAsync(EncodeGameClientFrame(1, 0x0160, [], sequence: 3), timeout.Token);
            Assert.Equal(new byte[] { 1, 0, 0, 0, 0 }, (await ReadUntilAsync(altStream, 1, 0x0160)).Body);
            var finalRoster = ParseGuildRoster(await RequestGuildFixtureRosterAsync(altStream, 0x008C, 4), all: true);
            Assert.Equal(4, finalRoster.Count);
            Assert.True(Assert.Single(finalRoster, r => r.Name == "SameAcctAlt").IsRepresentative);
            Assert.False(Assert.Single(finalRoster, r => r.Name == "GuildLeader").IsRepresentative);
            await ExitGuildFixtureAsync(altStream, 5);
        }
    }

    private async Task<TcpClient> OpenGuildApplicationPlayerAsync(string loginId, bool register, bool otherChannel = false)
    {
        const string password = "guild application fixture password";
        if (register)
        {
            using var registration = await http.PostAsJsonAsync(GateProbe.Register, new { loginId, password }, timeout.Token);
            Assert.Equal(System.Net.HttpStatusCode.Created, registration.StatusCode);
            await WaitForRegisteredAccountAsync(loginId);
        }
        using var response = await http.PostAsJsonAsync(GateProbe.Login, new { loginId, password }, timeout.Token);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token));
        return await LoginGameAsync(new(GameHost, AdvertisedGamePort + (otherChannel ? 1 : 0)),
            json.RootElement.GetProperty("mId").GetString()!,
            json.RootElement.GetProperty("ticket").GetString()!);
    }

    private async Task<(int AltId, int LeaderId, int ViceId, int OutsiderId)> SeedGuildApplicationFixtureAsync(string guildName)
    {
        await using var database = await OpenFixtureDatabaseAsync();
        await using (var seed = database.CreateCommand())
        {
            seed.CommandText = """
                INSERT INTO guilds(guild_id,name,name_key,promotion,level,created_at)
                VALUES(1,@name,@key,'欢迎加入',1,0);
                INSERT INTO guild_members(character_id,guild_id,is_leader,member_rank,joined_at)
                SELECT character_id,1,CASE WHEN name='GuildLeader' THEN 1 ELSE 0 END,
                       CASE WHEN name='ViceMember' THEN 2 ELSE 4 END,0
                FROM characters WHERE name IN ('GuildLeader','ViceMember');
                INSERT INTO guild_rank_settings(guild_id,rank,permission_mask) VALUES(1,1,0);
                """;
            seed.Parameters.AddWithValue("@name", guildName);
            seed.Parameters.AddWithValue("@key", guildName.ToUpperInvariant());
            Assert.Equal(4, await seed.ExecuteNonQueryAsync(timeout.Token));
        }

        return (
            await ReadCharacterIdAsync("SameAcctAlt"),
            await ReadCharacterIdAsync("GuildLeader"),
            await ReadCharacterIdAsync("ViceMember"),
            await ReadCharacterIdAsync("OutsiderApp"));

        async Task<int> ReadCharacterIdAsync(string name)
        {
            await using var cmd = database.CreateCommand();
            cmd.CommandText = "SELECT character_id FROM characters WHERE name=@name;";
            cmd.Parameters.AddWithValue("@name", name);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(timeout.Token));
        }
    }

    private async Task<List<GameFrame>> ReadFramesUntilAsync(NetworkStream stream, byte command, ushort type, int maximumFrames = 200)
    {
        var frames = new List<GameFrame>();
        for (var i = 0; i < maximumFrames; i++)
        {
            var frame = await ReadGameFrameAsync(stream, timeout.Token);
            frames.Add(frame);
            if (frame.Command == command && frame.Type == type)
                return frames;
        }
        throw new TimeoutException($"Did not observe frame ({command}, 0x{type:X4}) within {maximumFrames} frames.");
    }

    private static byte[] EncodeUtf8DStrings(params string[] values)
    {
        using var stream = new MemoryStream();
        Span<byte> length = stackalloc byte[4];
        foreach (var value in values)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            stream.Write(length);
            stream.Write(bytes);
        }
        return stream.ToArray();
    }

    private static uint ReadLeaderPermissionMaskFromGuildInfo(byte[] body)
    {
        using var reader = new BinaryReader(new MemoryStream(body));
        SkipDString(reader); // Guild name.
        _ = reader.ReadBytes(9); // Leader flag, 0, memberCount(2), level(1), 0(4), 0(1) -> wait: 1+1+2+1+4+1 = 10 bytes.
        _ = reader.ReadByte();
        SkipDString(reader); // Announcement.
        _ = reader.ReadBytes(8); // 3 feature bytes + mark(1) + 0(4).
        SkipDString(reader);
        SkipDString(reader);
        _ = reader.ReadUInt16(); // Attendance count.
        SkipDString(reader); // Promotion.
        _ = reader.ReadBytes(28); // Rank 0.
        return reader.ReadUInt32(); // Rank 1 permission mask.

        static void SkipDString(BinaryReader r) => _ = r.ReadBytes(r.ReadInt32());
    }

    private static List<(uint CharacterId, string Name, byte Job, byte GrowType, byte Level, string Message, uint Elapsed)>
        ParseGuildApplications(byte[] body)
    {
        using var reader = new BinaryReader(new MemoryStream(body));
        Assert.Equal((byte)1, reader.ReadByte());
        var count = reader.ReadInt32();
        var result = new List<(uint, string, byte, byte, byte, string, uint)>(count);
        for (var i = 0; i < count; i++)
        {
            var id = reader.ReadUInt32();
            var name = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
            var job = reader.ReadByte();
            var grow = reader.ReadByte();
            var level = reader.ReadByte();
            Assert.Equal((byte)0, reader.ReadByte());
            var message = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
            var elapsed = reader.ReadUInt32();
            result.Add((id, name, job, grow, level, message, elapsed));
        }
        Assert.Equal(reader.BaseStream.Length, reader.BaseStream.Position);
        return result;
    }

    private static List<(int CharacterId, string Name, byte Rank, int AccountId, bool IsRepresentative)>
        ParseGuildRoster(byte[] body, bool all)
    {
        using var reader = new BinaryReader(new MemoryStream(body));
        Assert.Equal((byte)1, reader.ReadByte());
        _ = reader.ReadUInt32();
        _ = reader.ReadBytes(reader.ReadInt32()); // Leader name.
        _ = reader.ReadUInt32();
        var count = reader.ReadUInt16();
        Assert.Equal(count, reader.ReadUInt16());
        var rows = new List<(int, string, byte, int, bool)>(count);
        for (var i = 0; i < count; i++)
        {
            var cid = reader.ReadInt32();
            var name = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
            _ = reader.ReadBytes(reader.ReadInt32()); // Memo.
            _ = reader.ReadUInt16(); // Level.
            _ = reader.ReadBytes(6); // Job, grow, server, channel, label, vis.
            var rank = reader.ReadByte();
            _ = reader.ReadUInt32(); // Offline.
            var accountId = reader.ReadInt32();
            var rep = reader.ReadBoolean();
            _ = reader.ReadBytes(reader.ReadInt32()); // Account alias.
            rows.Add((cid, name, rank, accountId, rep));
        }
        if (all)
            Assert.Equal(0u, reader.ReadUInt32());
        Assert.Equal(reader.BaseStream.Length, reader.BaseStream.Position);
        return rows;
    }
}
