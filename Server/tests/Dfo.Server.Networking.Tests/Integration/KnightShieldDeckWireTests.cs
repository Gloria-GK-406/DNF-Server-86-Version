using System.Buffers.Binary;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Networking.Tests.Characterization;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static Dfo.Server.Networking.Tests.Characterization.CharacterizationSteps;

namespace Dfo.Server.Networking.Tests.Integration;

[Collection(CharacterizationCollection.Name)]
public sealed class KnightShieldDeckWireTests
{
    private const int Level25Shield = 113370008;
    private const int Level35Shield = 113370029;
    private const int Level40Shield = 113370004;
    private const int Level45Shield = 113370026;
    private const int QuestShield = 113370007;
    private const int OtherCareerShield = 113370030;
    private const ushort ChangeDeck = 0x0292;
    private const ushort Deck = 0x0245;

    [PvfFact]
    public async Task Main_shield_updates_owner_and_visible_peers_through_both_deck_commands()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        using var player = await CreatePlayerAsync(server, ct);
        using var observer = await server.EnterWorldAsync("observer", "shield-observer", "ShieldPeer", ct);
        await player.MoveToSharedAreaAsync(ct);
        await observer.MoveToSharedAreaAsync(ct);
        await FenceAllAsync(ct, player, observer);

        await ChangeAsync(ChangeDeck, Body(Level35Shield, 0, 0, 0, 0), Level35Shield);
        await ExpectNoRefreshAsync(ChangeDeck, Body(Level35Shield, Level25Shield, 0, 0, 0), success: true);
        await ExpectNoRefreshAsync(ChangeDeck, Body(Level35Shield, Level25Shield, 0, 0, 0), success: true);
        await ExpectNoRefreshAsync(ChangeDeck, Body(Level45Shield, 0, 0, 0, 0), success: true);
        await ExpectNoRefreshAsync(0x0013, Move(33, 1, 0, 33, 4), success: true);
        await ExpectNoRefreshAsync(0x0013, Move(33, 0, 0, 33, 5), success: false);
        await ChangeAsync(0x0013, Move(34, 0, Level40Shield, 33, 0), Level40Shield);

        // Re-enter the area after a change so the public snapshot must be built from the saved deck.
        await observer.SendAsync(0x0024, Convert.FromHexString("01003E07FF00050100000000000000"), ct);
        await FenceAllAsync(ct, observer, player);
        await ChangeAsync(ChangeDeck, Body(Level25Shield, 0, 0, 0, 0), Level25Shield, peerVisible: false);
        var arrivalStart = observer.Frames.Count();
        await observer.MoveToSharedAreaAsync(ct);
        await player.FenceAsync(ct);
        var arrival = Assert.Single(observer.Frames.Skip(arrivalStart), frame => IsPublicStateOf(frame, player.WireUserId));
        Assert.Equal(Level25Shield, ReadPublicShield(arrival, player.WireUserId));

        await ChangeAsync(0x0013, Move(33, 0, 0, 34, 0), null);
        Assert.Equal(new int[5], await ReadStoredDeckAsync(server, player.WireUserId, ct));

        async Task ChangeAsync(ushort command, byte[] request, int? expectedShield, bool peerVisible = true)
        {
            var ownerStart = player.Frames.Count();
            var peerStart = observer.Frames.Count();
            await player.SendAsync(command, request, ct);
            await FenceAllAsync(ct, player, observer);
            var ownerFrames = player.Frames.Skip(ownerStart).Where(frame =>
                frame.Is(1, command) || frame.Is(0, Deck) || frame.Is(0, 0x0002)).ToArray();
            Assert.Equal(command == 0x0013 ? 4 : 3, ownerFrames.Length);
            Assert.True(ownerFrames[0].Is(1, command));
            Assert.Equal(1, ownerFrames[0].Body[0]);
            if (command == 0x0013) Assert.True(ownerFrames[1].Is(0, Deck));
            Assert.Equal(expectedShield, ReadPublicShield(ownerFrames[^2], player.WireUserId));
            Assert.Equal(expectedShield, ReadEquipmentShield(ownerFrames[^1]));
            var peerFrames = observer.Frames.Skip(peerStart).Where(frame => frame.Is(0, 0x0002));
            if (peerVisible)
                Assert.Equal(expectedShield, ReadPublicShield(Assert.Single(peerFrames), player.WireUserId));
            else
                Assert.Empty(peerFrames);
        }

        async Task ExpectNoRefreshAsync(ushort command, byte[] request, bool success)
        {
            var ownerStart = player.Frames.Count();
            var peerStart = observer.Frames.Count();
            await player.SendAsync(command, request, ct);
            await FenceAllAsync(ct, player, observer);
            var ownerFrames = player.Frames.Skip(ownerStart).ToArray();
            Assert.Equal(success ? 1 : 0, Assert.Single(ownerFrames, frame => frame.Is(1, command)).Body[0]);
            Assert.DoesNotContain(ownerFrames, frame => frame.Is(0, 0x0002));
            Assert.DoesNotContain(observer.Frames.Skip(peerStart), frame => frame.Is(0, 0x0002));
        }
    }

    [PvfFact]
    public async Task Physical_support_weapon_wins_and_masks_both_main_shield_edits()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        const int supportWeapon = 101040191;
        using var player = await CreatePlayerAsync(server, ct, supportWeapon: supportWeapon);
        var knight = player.WireUserId;
        AssertShieldInEquipment(player, supportWeapon);
        Assert.Equal(supportWeapon, ReadPublicShield(Assert.Single(player.Frames, frame => IsPublicStateOf(frame, knight)), knight));
        using var observer = await server.EnterWorldAsync("observer", "shield-observer", "ShieldPeer", ct);
        await player.MoveToSharedAreaAsync(ct);
        await observer.MoveToSharedAreaAsync(ct);
        await FenceAllAsync(ct, player, observer);
        Assert.Equal(supportWeapon, ReadPublicShield(Assert.Single(observer.Frames, frame => IsPublicStateOf(frame, knight)), knight));

        var ownerStart = player.Frames.Count();
        var peerStart = observer.Frames.Count();
        var saved = Body(Level35Shield, 0, 0, 0, 0);
        await player.SendAsync(ChangeDeck, saved, ct);
        Assert.Equal(Ack(saved), (await player.ReadUntilAsync(frame => frame.Is(1, ChangeDeck), ct)).Body.ToArray());
        await player.SendAsync(0x0013, Move(33, 0, 0, 34, 0), ct);
        await AssertMoveAsync(player, Body(0, 0, 0, 0, 0), ct);
        await FenceAllAsync(ct, player, observer);
        Assert.DoesNotContain(player.Frames.Skip(ownerStart), frame => frame.Is(0, 0x0002));
        Assert.DoesNotContain(observer.Frames.Skip(peerStart), frame => frame.Is(0, 0x0002));
        Assert.Equal(new int[5], await ReadStoredDeckAsync(server, knight, ct));

        await observer.SendAsync(0x0024, Convert.FromHexString("01003E07FF00050100000000000000"), ct);
        await FenceAllAsync(ct, observer, player);
        var arrivalStart = observer.Frames.Count();
        await observer.MoveToSharedAreaAsync(ct);
        var arrival = Assert.Single(observer.Frames.Skip(arrivalStart), frame => IsPublicStateOf(frame, knight));
        Assert.Equal(supportWeapon, ReadPublicShield(arrival, knight));
    }

    [PvfFact]
    public async Task Save_and_move_apply_whole_snapshots_while_refusals_keep_the_current_deck()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        using var player = await CreatePlayerAsync(server, ct, includeOtherCharacter: true);
        var knight = player.WireUserId;
        var standing = await server.Services.GetRequiredService<ICharacterTable>().FindStandingAsync(new(knight), ct);
        Assert.Equal(new CharacterStandingRow(12, 17, 40), standing);
        var definitions = await server.Services.GetRequiredService<IKnightShieldDefinitionSource>().GetAsync(ct);
        Assert.Equal(new KnightShieldDefinition(Level35Shield, 0, 35, 0), definitions.GetValueOrDefault(Level35Shield));
        var original = Body(Level25Shield, 0, 0, 0, 0);
        Assert.Equal(original, player.Frames.Single(frame => frame.Is(0, Deck)).Body.ToArray());

        byte[] saved = Body(Level35Shield, 0, Level25Shield, 0, 0);
        await player.SendAsync(ChangeDeck, saved, ct);
        Assert.Equal(Ack(saved), (await player.ReadUntilAsync(frame => frame.Is(1, ChangeDeck), ct)).Body.ToArray());
        Assert.Equal(new[] { Level35Shield, 0, Level25Shield, 0, 0 }, await ReadStoredDeckAsync(server, knight, ct));

        foreach (var bad in new[]
                 {
                     Body(Level45Shield, 0, 0, 0, 0), Body(QuestShield, 0, 0, 0, 0),
                     Body(OtherCareerShield, 0, 0, 0, 0), Body(27600, 0, 0, 0, 0),
                     Body(-1, 0, 0, 0, 0), Body(Level25Shield, Level25Shield, 0, 0, 0), saved[..19]
                 })
        {
            await player.SendAsync(ChangeDeck, bad, ct);
            Assert.Equal(Ack(saved), (await player.ReadUntilAsync(frame => frame.Is(1, ChangeDeck), ct)).Body.ToArray());
        }
        Assert.Equal(new[] { Level35Shield, 0, Level25Shield, 0, 0 }, await ReadStoredDeckAsync(server, knight, ct));

        // The character's quest history grants the catalog entry; there is no bag instance.
        await server.ExecuteSqlAsync($"""
            INSERT INTO character_invisible_flags(character_id, slot_index, flag_value)
            VALUES({knight},12735,1),({knight},12786,1)
            ON CONFLICT(character_id, slot_index) DO UPDATE SET flag_value=1;
            """, ct);
        var first = Body(QuestShield, 0, 0, 0, 0);
        var second = Body(Level40Shield, 0, QuestShield, 0, 0);
        await player.SendAsync(ChangeDeck, first, ct);
        await player.SendAsync(ChangeDeck, second, ct);
        Assert.Equal(Ack(first), (await player.ReadUntilAsync(frame => frame.Is(1, ChangeDeck), ct)).Body.ToArray());
        Assert.Equal(Ack(second), (await player.ReadUntilAsync(frame => frame.Is(1, ChangeDeck), ct)).Body.ToArray());
        Assert.Equal(new[] { Level40Shield, 0, QuestShield, 0, 0 }, await ReadStoredDeckAsync(server, knight, ct));

        var beforeReplay = player.Frames.Count();
        await player.SendAsync(ChangeDeck, original, ct, replaySequence: player.LastOutboundSequence);
        await player.FenceAsync(ct);
        Assert.DoesNotContain(player.Frames.Skip(beforeReplay), frame => frame.Is(1, ChangeDeck));
        Assert.Equal(new[] { Level40Shield, 0, QuestShield, 0, 0 }, await ReadStoredDeckAsync(server, knight, ct));

        await player.SendAsync(0x0013, Move(34, 0, Level25Shield, 33, 4), ct);
        await AssertMoveAsync(player, Body(Level40Shield, 0, QuestShield, 0, Level25Shield), ct);
        var swap = Move(33, 4, 0, 33, 0);
        await player.SendAsync(0x0013, swap, ct);
        await AssertMoveAsync(player, Body(Level25Shield, 0, QuestShield, 0, Level40Shield), ct);
        var beforeSwapReplay = player.Frames.Count();
        await player.SendAsync(0x0013, swap, ct, replaySequence: player.LastOutboundSequence);
        await player.FenceAsync(ct);
        Assert.DoesNotContain(player.Frames.Skip(beforeSwapReplay), frame => frame.Is(1, 0x0013) || frame.Is(0, Deck));
        Assert.Equal(new[] { Level25Shield, 0, QuestShield, 0, Level40Shield }, await ReadStoredDeckAsync(server, knight, ct));
        await player.SendAsync(0x0013, Move(33, 2, 0, 34, 0), ct);
        var final = Body(Level25Shield, 0, 0, 0, Level40Shield);
        await AssertMoveAsync(player, final, ct);
        await player.SendAsync(0x0013, Move(34, 0, Level35Shield, 33, 5), ct);
        Assert.Equal(new byte[] { 0, 23, 34, 33 },
            (await player.ReadUntilAsync(frame => frame.Is(1, 0x0013), ct)).Body.ToArray());
        Assert.Equal(new[] { Level25Shield, 0, 0, 0, Level40Shield }, await ReadStoredDeckAsync(server, knight, ct));

        await player.SendAsync(0x0007, [], ct);
        Assert.Equal(new byte[20], (await player.ReadUntilAsync(frame => frame.Is(0, Deck), ct)).Body.ToArray());
        await player.FenceAsync(ct);
        var beforeOther = player.Frames.Count();
        await player.SelectCharacterAsync(ct, rosterIndex: 1);
        Assert.DoesNotContain(player.Frames.Skip(beforeOther), frame => frame.Is(0, Deck));
        var beforeNonKnight = player.Frames.Count();
        await player.SendAsync(ChangeDeck, saved, ct);
        Assert.Equal(new byte[] { 0, 2 }, (await player.ReadUntilAsync(frame => frame.Is(1, ChangeDeck), ct)).Body.ToArray());
        await player.SendAsync(0x0013, Move(34, 0, Level25Shield, 33, 0), ct);
        Assert.Equal(new byte[] { 0, 23, 34, 33 },
            (await player.ReadUntilAsync(frame => frame.Is(1, 0x0013), ct)).Body.ToArray());
        await player.FenceAsync(ct);
        Assert.DoesNotContain(player.Frames.Skip(beforeNonKnight), frame => frame.Is(0, 0x0002) || frame.Is(0, Deck));
        Assert.Equal(new int[5], await ReadStoredDeckAsync(server, player.WireUserId, ct));
        player.Dispose();

        using var relogged = await server.ConnectAsync("knight-relog", ct);
        var credentials = await server.IssueTicketAsync("knight-shield-test", ct);
        await relogged.LoginAsync(credentials.MId, credentials.Ticket, ct);
        await relogged.SelectCharacterAsync(ct);
        Assert.Equal(knight, relogged.WireUserId);
        Assert.Equal(final, relogged.Frames.Single(frame => frame.Is(0, Deck)).Body.ToArray());
        AssertShieldInEquipment(relogged, Level25Shield);
        var publicState = Assert.Single(relogged.Frames, frame => IsPublicStateOf(frame, knight));
        Assert.Equal(Level25Shield, ReadPublicShield(publicState, knight));

        var empty = new byte[20];
        await relogged.SendAsync(ChangeDeck, empty, ct);
        Assert.Equal(Ack(empty), (await relogged.ReadUntilAsync(frame => frame.Is(1, ChangeDeck), ct)).Body.ToArray());
        Assert.Equal(new int[5], await ReadStoredDeckAsync(server, knight, ct));
    }

    [PvfFact]
    public async Task Second_insert_failure_rolls_back_deleted_and_inserted_slots()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        using var player = await CreatePlayerAsync(server, ct);
        await server.ExecuteSqlAsync("""
            CREATE TRIGGER refuse_shield_slot BEFORE INSERT ON character_knight_shield_deck
            WHEN new.slot_index = 2 BEGIN SELECT RAISE(ABORT, 'test second shield write failure'); END;
            """, ct);

        var before = player.Frames.Count();
        await player.SendAsync(ChangeDeck, Body(Level35Shield, 0, Level40Shield, 0, 0), ct);
        await player.ReadUntilClosedAsync(ct);

        Assert.DoesNotContain(player.Frames.Skip(before), frame => frame.Is(1, ChangeDeck) || frame.Is(0, 0x0002));
        Assert.Equal(new[] { Level25Shield, 0, 0, 0, 0 }, await ReadStoredDeckAsync(server, player.WireUserId, ct));
    }

    private static async Task<WireClient> CreatePlayerAsync(CharacterizationHost server, CancellationToken ct,
        bool includeOtherCharacter = false, int? supportWeapon = null)
    {
        var credentials = await server.RegisterAndIssueTicketAsync("knight-shield-test", ct);
        var player = await server.ConnectAsync("knight", ct);
        try
        {
            await player.LoginAsync(credentials.MId, credentials.Ticket, ct);
            await player.CreateCharacterAsync("ShieldKnight", ct, job: 12);
            if (includeOtherCharacter) await player.CreateCharacterAsync("OtherClass", ct);
            var experience = server.Services.GetRequiredService<IExperienceRuleService>().CharacterScale().ExperienceForLevel(40);
            await server.ExecuteSqlAsync($"""
                UPDATE characters SET exp={experience}, grow_type=17 WHERE job=12;
                INSERT INTO character_knight_shield_deck(character_id, slot_index, shield_item_id)
                SELECT character_id, 0, {Level25Shield} FROM characters WHERE job=12;
                """, ct);
            if (supportWeapon is { } itemId)
            {
                var core = new byte[82];
                core[0] = 1;
                BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(1), itemId);
                core[9] = 5; // A real enhancement survives the projection.
                BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(21), -1);
                core[66] = byte.MaxValue;
                await server.ExecuteSqlAsync($"""
                    INSERT INTO items(item_core) VALUES (X'{Convert.ToHexString(core)}');
                    INSERT INTO item_slots(owner_scope, owner_id, list_type, slot_index, kind, id, core_uid, count)
                    SELECT 'character', character_id, 3, 24, 'world', last_insert_rowid(), last_insert_rowid(), 1
                    FROM characters WHERE job=12;
                    """, ct);
            }
            await player.SelectCharacterAsync(ct);
            return player;
        }
        catch
        {
            player.Dispose();
            throw;
        }
    }

    private static async Task AssertMoveAsync(WireClient player, byte[] expected, CancellationToken ct)
    {
        var ack = await player.ReadUntilAsync(frame => frame.Is(1, 0x0013), ct);
        Assert.Equal(1, ack.Body[0]);
        var notice = await player.ReadUntilAsync(frame => frame.Is(0, Deck), ct);
        Assert.Equal(expected, notice.Body.ToArray());
    }

    private static void AssertShieldInEquipment(WireClient player, int itemId)
    {
        var frame = Assert.Single(player.Frames, frame => frame.Is(0, 0x0002) && frame.Body[0] == 1);
        Assert.Equal(itemId, ReadEquipmentShield(frame));
    }

    private static int? ReadEquipmentShield(WireFrame frame)
    {
        Assert.True(frame.Is(0, 0x0002));
        Assert.Equal(1, frame.Body[0]);
        const int countOffset = 117;
        const int plainEquipmentSize = 60;
        // This fixture has only plain starting gear, and the support slot is the last equipped slot.
        var lastEntry = frame.Body.Slice(countOffset + 1 + (frame.Body[countOffset] - 1) * plainEquipmentSize);
        return lastEntry[0] == 24 ? BinaryPrimitives.ReadInt32LittleEndian(lastEntry[1..]) : null;
    }

    private static int? ReadPublicShield(WireFrame frame, ushort owner)
    {
        Assert.True(IsPublicStateOf(frame, owner));
        var body = frame.Body;
        var nameLength = BinaryPrimitives.ReadInt32LittleEndian(body[43..]);
        var countOffset = 53 + nameLength;
        var count = body[countOffset];
        var parts = body[(countOffset + 1)..];
        for (var i = 0; i < count; i++)
        {
            if (parts[0] == 24) return BinaryPrimitives.ReadInt32LittleEndian(parts[1..]);
            parts = parts[(19 + BinaryPrimitives.ReadInt32LittleEndian(parts[5..]))..];
        }
        return null;
    }

    private static bool IsPublicStateOf(WireFrame frame, ushort owner) =>
        frame.Is(0, 0x0002) && frame.Body[0] == 0 && BinaryPrimitives.ReadUInt16LittleEndian(frame.Body[41..]) == owner;

    private static async Task<int[]> ReadStoredDeckAsync(CharacterizationHost server, ushort characterId, CancellationToken ct)
    {
        await using var connection = new SqliteConnection($"Data Source={server.DatabasePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT slot_index, shield_item_id FROM character_knight_shield_deck WHERE character_id=$id";
        command.Parameters.AddWithValue("$id", characterId);
        var deck = new int[5];
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            deck[reader.GetInt32(0)] = reader.GetInt32(1);
        return deck;
    }

    private static byte[] Body(params int[] slots) =>
        slots.SelectMany(slot => U32(unchecked((uint)slot))).ToArray();

    private static byte[] Ack(byte[] deck) => [1, 0, .. deck];

    private static byte[] Move(byte source, ushort from, int item, byte destination, ushort to) =>
        [source, .. U16(from), .. U32((uint)item), .. U32(0), destination, .. U16(to), .. new byte[14]];
}
