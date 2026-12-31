using System.Buffers.Binary;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.DungeonSelection;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Dfo.Server.Application.Tests.World.DungeonSelectionParty;

namespace Dfo.Server.Application.Tests.World;

public sealed class HellAccessSelectionTests
{
    [PvfFact]
    public async Task Solo_without_access_receives_own_slot_at_the_gate()
    {
        using var f = Create();
        SeedCharacter(f, 1, 85, [4391]);
        f.Sql("INSERT INTO character_invisible_flags(character_id,slot_index,flag_value) VALUES(1,2002,0)");
        CrossGate(f, 22, 2);
        await OpenAsync(f);
        var frame = Assert.Single(f.Sender.Outbound.Frames, x => x[0] == 0 && BinaryPrimitives.ReadUInt16LittleEndian(x.AsSpan(1)) == 0x001B);
        Assert.Equal(1, frame[15 + 8]);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(15 + 9)));

        // Same session reopens after the old entry intent was consumed, with no standing in town.
        TestGameplay.Run(f.Services, () => f.Services.GetRequiredService<IDungeonEntryIntentDomainService>().Consume(f.Session));
        await OpenAsync(f);
        Assert.Equal(new byte[] { 0 }, Latest(f, f.Connection).BlockedHellSlots);
        SeedCompletedQuest(f, 1, 2002);
        await OpenAsync(f);
        Assert.Empty(Latest(f, f.Connection).BlockedHellSlots);
    }

    [PvfFact]
    public async Task Everyone_receives_the_same_slots_as_each_member_gains_access()
    {
        using var f = Create();
        SeedCharacter(f, 1, 85, []);
        var (peer, connection) = AddOnlineCharacter(f, 2, 3, "hellpeer", 85, [4391]);
        FormParty(f.Services, f.Session, peer);
        CrossGate(f, 22, 2);
        await CheckAsync([0, 1]);
        SeedCompletedQuest(f, 1, 2002);
        await CheckAsync([1]);
        SeedCompletedQuest(f, 3, 2002);
        await CheckAsync([]);

        async Task CheckAsync(byte[] expected)
        {
            await OpenAsync(f);
            Assert.Equal(expected, Latest(f, f.Connection).BlockedHellSlots);
            Assert.Equal(expected, Latest(f, connection).BlockedHellSlots);
        }
    }

    [PvfFact]
    public async Task An_unlisted_quest_is_still_a_requirement_but_directed_entry_does_not_open_the_picker()
    {
        using var f = Create();
        SeedCharacter(f, 1, 85, []);
        CrossGate(f, 6, 2);
        await OpenAsync(f, 80);
        Assert.Empty(Latest(f, f.Connection).BlockedHellSlots);
        await OpenAsync(f);
        Assert.Equal(new byte[] { 0 }, Latest(f, f.Connection).BlockedHellSlots);
        SeedCompletedQuest(f, 1, 2613);
        await OpenAsync(f);
        Assert.Empty(Latest(f, f.Connection).BlockedHellSlots);
    }

    [PvfFact]
    public async Task No_access_requirement_leaves_selection_unblocked()
    {
        using var f = Create();
        SeedCharacter(f, 1, 85, []);
        CrossGate(f, 21, 2);
        await OpenAsync(f);
        Assert.Empty(Latest(f, f.Connection).BlockedHellSlots);
    }

    private static ShopFixture Create() => new(
        s => s.AddSingleton<ICharacterSkillPointDomainService, CharacterSkillPointDomainService>(), useArchive: true);

    private static void CrossGate(ShopFixture f, byte town, byte area) =>
        TestGameplay.Run(f.Services, () => Assert.NotNull(f.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>()
            .CrossInto(f.Session, new TownAreaKey(1, town, area), 10, 10, true)));

    private static async Task OpenAsync(ShopFixture f, ushort selection = 0) =>
        await f.Services.GetRequiredService<EnterSelectDungeonHandler>().HandleAsync(
            new NetworkDispatchContext(f.Connection), new EnterSelectDungeonRequest(GameMessageMetadata.Empty, selection), default);

    private static EnterSelectDungeonNotification Latest(ShopFixture f, NetworkConnectionContext connection) =>
        f.Sender.Outbound.MessagesFor(connection.ConnectionId).OfType<EnterSelectDungeonNotification>().Last();
}
