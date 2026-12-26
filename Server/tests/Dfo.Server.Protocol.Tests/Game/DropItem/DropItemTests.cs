using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Protocol.Game.Dungeons;
using Dfo.Server.Application.Commands;
using Dfo.Server.Testing;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.DropItem;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Tests.Game.DropItem;

[Trait("Category", "Unit")]
public sealed class DropItemTests
{
    [Fact]
    public void Partial_drop_ack_uses_debited_count_and_notification_keeps_scene_and_source_slots_distinct()
    {
        var ack = Assert.Single(new DropItemResponseEncoder().Encode(new DropItemResponse(InventoryContainerType.Main, 91, 3)));
        Assert.Equal(Convert.FromHexString("01005B0003000000"), ack[15..]);
        var core = new ItemSnapshot { ItemId = 3037, LegacyKind = 2, IsPile = true, Count = 3 }.ToCore();
        var frame = Assert.Single(new PlayerDropEncoder().Encode(new PlayerDropNotification(7, 119, 194, 55,
            new InventoryItemState(null, 91, core), DateTimeOffset.UnixEpoch)));
        Assert.Equal(127, frame.Length);
        Assert.Equal(Convert.FromHexString("002800"), frame[..3]);
        Assert.Equal(Convert.FromHexString("07007700C20037005B00DD0B000003000000"), frame[15..33]);
        Assert.Equal(Convert.FromHexString("000700"), frame[^3..]);
    }

    [Fact]
    public void Registered_decoder_matches_issue_111()
    {
        var services = new ServiceCollection();
        new ProtocolModule().ConfigureServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        var registration = Assert.Single(provider.GetServices<GameMessageDecoderRegistration>(),
            row => row.Selector == 1 && row.Type == 0x002F);
        var decoder = (IGameMessageDecoder)provider.GetRequiredService(registration.DecoderType);
        var request = Assert.IsType<DropItemRequest>(decoder.Decode(GameMessageMetadata.Empty,
            Convert.FromHexString("7700C200005B000A00000000")));
        Assert.Equal(ClientMessageType.GameDropItem, request.MessageType);
        Assert.Equal(new GameSlot(InventoryContainerType.Main, 91), request.Slot);
        Assert.Equal(((ushort)119, (ushort)194, 10u, (byte)0),
            (request.X, request.Y, request.Count, request.Unknown11));
    }

    [Theory]
    [InlineData(11)]
    [InlineData(13)]
    public void Rejects_other_layouts(int length) =>
        Assert.Throws<InvalidDataException>(() =>
            new DropItemMessageDecoder().Decode(GameMessageMetadata.Empty, new byte[length]));

    [Theory]
    [InlineData("7700C200005B000A00000000", "001100")]
    [InlineData("7700C20001FFFF0000000001", "001101")]
    [InlineData("7700C20000FFFFFFFFFFFFFF", "001100")]
    public async Task Each_attempt_only_replies_to_sender_even_on_repeat(string body, string refusal)
    {
        var request = Assert.IsType<DropItemRequest>(new DropItemMessageDecoder()
            .Decode(GameMessageMetadata.Empty, Convert.FromHexString(body)));
        var dispatch = new NetworkDispatchContext(new NetworkConnectionContext(new("drop"), NetworkEndpointKind.Game, 10011));
        var outbox = new Outbox();
        var sessions = TestRequired.Absent<ISelectedSessionDomainService>((_, _) => null);
        var runs = TestRequired.Absent<IDungeonRunQueryDomainService>();
        var handler = new GameDropItemCommandHandler(outbox, sessions, TestRequired.Absent<IPlayerDropDomainService>(),
            TestRequired.Absent<ICommandWorkUnits>(), TestRequired.Absent<IPartyService>(), new(), runs, TimeProvider.System);
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            Assert.False(await handler.HandleAsync(new(Guid.NewGuid(), typeof(GameDropItemCommand),
                typeof(GameDropItemCommandHandler)), new(dispatch, request), default));
            Assert.Equal(attempt, outbox.Sent.Count);
            var (id, message) = outbox.Sent[^1];
            Assert.Equal(dispatch.Connection.ConnectionId, id);
            var frame = Assert.Single(new DropItemResponseEncoder().Encode(Assert.IsType<DropItemResponse>(message)));
            Assert.Equal(Convert.FromHexString("012F00120000000000000000000000" + refusal), frame);
        }
    }

    private sealed class Outbox : IGameCommandOutbox
    {
        public List<(NetworkConnectionId, IGameCmdMessage)> Sent { get; } = [];

        public ValueTask RegisterCmdAsync(NetworkConnectionId id, IGameCmdMessage message, CancellationToken ct)
        {
            Sent.Add((id, message));
            return ValueTask.CompletedTask;
        }

        public ValueTask RegisterNotiAsync(NetworkConnectionId id, IGameNotiMessage message, CancellationToken ct) =>
            throw new NotSupportedException();
        public ValueTask RegisterBatchAsync(NetworkConnectionContext connection, IReadOnlyList<IGameServerMessage> messages, CancellationToken ct) =>
            throw new NotSupportedException();
        public ValueTask RegisterExplicitAsync(NetworkConnectionId id, GameExplicitMessageDelivery delivery, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
