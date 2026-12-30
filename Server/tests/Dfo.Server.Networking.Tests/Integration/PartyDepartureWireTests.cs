using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Dfo.Server.Networking.Tests.Characterization;
using Dfo.Server.Testing;
using static Dfo.Server.Networking.Tests.Characterization.CharacterizationSteps;

namespace Dfo.Server.Networking.Tests.Integration;

[Collection(CharacterizationCollection.Name)]
public sealed class PartyDepartureWireTests
{
    public enum Exit { Leave, Kick, Disconnect, ReturnToSelection }

    [PvfFact]
    public async Task Creating_a_solo_party_only_sends_the_initial_roster()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        using var owner = await server.EnterWorldAsync("owner", "solo-player", "Solo", ct);
        await owner.MoveToSharedAreaAsync(ct);
        var start = owner.Frames.Count();
        await owner.SendAsync(0x000C, Convert.FromHexString("0100010000004104000000000500020100"), ct);
        await owner.FenceAsync(ct);
        var roster = Assert.Single(owner.Frames.Skip(start), f => f.Is(0, 9));
        Assert.NotEqual((ushort)0, PartyId(roster));
        AssertRoster(roster, PartyId(roster), 0, owner.WireUserId);
    }

    [PvfTheory]
    [InlineData(Exit.Leave, true, false)]
    [InlineData(Exit.Leave, false, false)]
    [InlineData(Exit.Kick, false, false)]
    [InlineData(Exit.Disconnect, true, false)]
    [InlineData(Exit.Disconnect, false, false)]
    [InlineData(Exit.Disconnect, true, true)]
    [InlineData(Exit.Disconnect, false, true)]
    [InlineData(Exit.ReturnToSelection, true, false)]
    [InlineData(Exit.ReturnToSelection, false, false)]
    public async Task Survivor_gets_one_same_id_roster_before_any_town_removal(Exit exit, bool leaderLeaves, bool differentArea)
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        var (leader, member) = await TwoPlayersInTownAsync(server, ct);
        using var leaver = leaderLeaves ? leader : member;
        using var survivor = leaderLeaves ? member : leader;
        await FormPartyAsync(leader, member, ct);
        var id = PartyId(survivor.Frames.Last(f => f.Is(0, 9)));
        if (differentArea)
        {
            await leaver.SendAsync(0x0024, Convert.FromHexString("01020B0086010501000000000000"), ct);
            await FenceAllAsync(ct, leaver, survivor);
        }

        var leaverStart = leaver.Frames.Count();
        var start = survivor.Frames.Count();
        switch (exit)
        {
            case Exit.Leave:
                await leaver.SendAsync(0x000D, [], ct);
                await leaver.FenceAsync(ct);
                break;
            case Exit.Kick:
                await survivor.SendAsync(0x000E, [1], ct);
                break;
            case Exit.Disconnect:
                leaver.Dispose();
                await survivor.ReadUntilAsync(f => f.Is(0, 9), ct);
                break;
            case Exit.ReturnToSelection:
                await leaver.SendAsync(0x0007, [], ct);
                await leaver.FenceAsync(ct);
                break;
        }

        await survivor.FenceAsync(ct);
        var frames = survivor.Frames.Skip(start).Where(f => f.IsNoti && f.Type is 0x99 or 0x0B or 9 or 6).ToArray();
        bool townRemoval = !differentArea && exit is Exit.Disconnect or Exit.ReturnToSelection;
        Assert.Equal<ushort>(townRemoval ? [0x99, 0x0B, 9, 6] : [0x99, 0x0B, 9], frames.Select(f => f.Type));
        AssertRoster(frames[2], id, leaderLeaves ? (byte)1 : (byte)0,
            leaderLeaves ? ushort.MaxValue : leader.WireUserId, leaderLeaves ? member.WireUserId : ushort.MaxValue);

        if (exit is Exit.Leave or Exit.Kick)
        {
            await leaver.FenceAsync(ct);
            var oldView = leaver.Frames.Skip(leaverStart).First(f => f.Is(0, 9));
            Assert.Equal(id, PartyId(oldView));
            Assert.Equal(3, oldView.Body[4]);
        }

        // The negative answer is a normal empty leave. Only now may the last member receive a clear.
        start = survivor.Frames.Count();
        await survivor.SendAsync(0x000D, [], ct);
        await survivor.FenceAsync(ct);
        var clear = Assert.Single(survivor.Frames.Skip(start), f => f.Is(0, 9));
        Assert.Equal(id, PartyId(clear));
        Assert.Equal(3, clear.Body[4]);
    }

    [PvfFact]
    public async Task Successor_can_reinvite_the_old_leader_without_moving_survivors_or_recreating_the_directory_entry()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        var (a, b) = await TwoPlayersInTownAsync(server, ct);
        using var leader = a;
        using var next = b;
        using var third = await server.EnterWorldAsync("third", "third-player", "Third", ct);
        using var observer = await server.EnterWorldAsync("watch", "watch-player", "Watch", ct);
        await third.MoveToSharedAreaAsync(ct);
        await observer.MoveToSharedAreaAsync(ct);
        await FormPartyAsync(leader, next, ct);
        await FormPartyAsync(leader, third, ct);
        await FenceAllAsync(ct, next, observer);
        var id = PartyId(next.Frames.Last(f => f.Is(0, 9)));
        WireClient[] watching = [next, third, observer];
        var starts = watching.ToDictionary(c => c, c => c.Frames.Count());

        await leader.SendAsync(0x000D, [], ct);
        await FenceAllAsync(ct, leader, next, third, observer);
        foreach (var client in watching)
            AssertRoster(Assert.Single(client.Frames.Skip(starts[client]), f => f.Is(0, 9)),
                id, 1, ushort.MaxValue, next.WireUserId, third.WireUserId);

        await third.SendAsync(0x000D, [], ct);
        await FenceAllAsync(ct, third, next);
        AssertRoster(next.Frames.Last(f => f.Is(0, 9)), id, 1, ushort.MaxValue, next.WireUserId);
        await FormPartyAsync(next, leader, ct);
        AssertRoster(next.Frames.Last(f => f.Is(0, 9)), id, 1, leader.WireUserId, next.WireUserId);
    }

    [PvfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Channel_switch_removes_the_old_session_once_after_the_singleton_roster(bool leaderLeaves)
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        var port = TestTcpPorts.Allocate();
        await using var server = await CharacterizationHost.StartAsync(new CharacterizationOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["Networking:GamePorts:1"] = port.ToString(),
                ["Channel:Channels:1:Id"] = "12",
                ["Channel:Channels:1:Name"] = "#ch.12",
                ["Channel:Channels:1:Host"] = "127.0.0.1",
                ["Channel:Channels:1:Port"] = port.ToString(),
            },
        }, ct);
        var (account, ticket) = await server.RegisterAndIssueTicketAsync("moving-player", ct);
        using var moving = await server.ConnectAsync("moving", ct);
        await moving.LoginAsync(account, ticket, ct);
        await moving.CreateCharacterAsync("Moving", ct);
        await moving.SelectCharacterAsync(ct);
        using var staying = await server.EnterWorldAsync("staying", "staying-player", "Staying", ct);
        await moving.MoveToSharedAreaAsync(ct);
        await staying.MoveToSharedAreaAsync(ct);
        await FormPartyAsync(leaderLeaves ? moving : staying, leaderLeaves ? staying : moving, ct);
        var id = PartyId(staying.Frames.Last(f => f.Is(0, 9)));
        var start = staying.Frames.Count();

        await moving.SendAsync(0x0003, [], ct);
        await moving.ReadUntilAsync(f => f.Is(1, 3), ct);
        moving.Dispose();
        await staying.ReadUntilAsync(f => f.Is(0, 6), ct);
        using var socket = new TcpClient { NoDelay = true };
        await socket.ConnectAsync(IPAddress.Loopback, port, ct);
        using var arrived = new WireClient("channel-12", socket);
        await arrived.LoginAsync(account, ticket, ct);
        await arrived.SelectCharacterAsync(ct);
        await staying.FenceAsync(ct);

        var frames = staying.Frames.Skip(start).Where(f => f.Is(0, 9) || f.Is(0, 6)).ToArray();
        Assert.Equal<ushort>([9, 6], frames.Select(f => f.Type));
        AssertRoster(frames[0], id, leaderLeaves ? (byte)1 : (byte)0,
            leaderLeaves ? ushort.MaxValue : staying.WireUserId, leaderLeaves ? staying.WireUserId : ushort.MaxValue);
    }

    private static ushort PartyId(WireFrame frame) => BinaryPrimitives.ReadUInt16LittleEndian(frame.Body[2..]);

    private static void AssertRoster(WireFrame frame, ushort id, byte leaderSlot, params ushort[] users)
    {
        Assert.Equal(id, PartyId(frame));
        Assert.Equal(0, frame.Body[4]);
        var roster = frame.Body[^44..];
        Assert.Equal(leaderSlot, roster[41]);
        for (var slot = 0; slot < 8; slot++)
            Assert.Equal(slot < users.Length ? users[slot] : ushort.MaxValue,
                BinaryPrimitives.ReadUInt16LittleEndian(roster[(slot * 5)..]));
    }
}
