using System.Buffers.Binary;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Networking.Tests.Characterization;

[Collection(CharacterizationCollection.Name)]
public sealed class EquipmentEffectRuneWireTests
{
    private const int PeachRune = 2682369;
    private const int RemoveRune = 2682371;
    private const int RareWeapon = 101010339;
    private const int CommonWeapon = 27600;
    private const int Armor = 10400;

    private const short RareWeaponSlot = 60;
    private const short CommonWeaponSlot = 61;
    private const short SealedWeaponSlot = 62;
    private const short ArmorSlot = 63;
    private const short PeachRuneSlot = 110;
    private const short RemoveRuneSlot = 111;

    [PvfFact]
    public async Task Weapon_effect_rune_0x039F_validates_applies_persists_and_removes_over_tcp()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        long weaponUid;

        using (var client = await server.EnterWorldAsync("rune-effect", "rune-wire", "RuneTest", ct,
            () => SeedAsync(server, ct)))
        {
            weaponUid = await WeaponUidAsync(server, ct);

            // Rejections must never consume runes.
            await AssertRefusedAsync(client, BuildRequest(CommonWeaponSlot, PeachRuneSlot), 0x11, ct);
            await AssertRefusedAsync(client, BuildRequest(SealedWeaponSlot, PeachRuneSlot), 0x12, ct);
            await AssertRefusedAsync(client, BuildRequest(ArmorSlot, PeachRuneSlot), 0x11, ct);
            await AssertRefusedAsync(client, BuildRequest(RareWeaponSlot, RemoveRuneSlot), 0x11, ct);
            await AssertRefusedAsync(client, [0x01, 0x02, 0x03], 0x11, ct);

            // Apply peach flower rune (effect 1) with arbitrary non-zero prefix bytes (A21 stack garbage).
            var applyBody = BuildRequest(RareWeaponSlot, PeachRuneSlot, noise: 0xAB);
            var applySequence = checked((ushort)(client.LastOutboundSequence + 1));
            var frames = await RequestAsync(client, 0x039F, applyBody, ct);

            var ack = Assert.Single(frames, frame => frame.Is(1, 0x039F));
            Assert.Equal(17, ack.Body.Length);
            Assert.Equal(1, ack.Body[0]);
            Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(ack.Body.Slice(1, 4)));
            Assert.Equal(RareWeapon, BinaryPrimitives.ReadInt32LittleEndian(ack.Body.Slice(5, 4)));
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.Slice(9, 4)));
            Assert.Equal(RareWeaponSlot, BinaryPrimitives.ReadInt32LittleEndian(ack.Body.Slice(13, 4)));

            var updates = frames.Where(frame => frame.Is(0, 0x000E)).ToArray();
            Assert.Equal(2, updates.Length);
            Assert.True(Array.IndexOf(frames, updates[1]) < Array.IndexOf(frames, ack));
            var weaponUpdate = updates.Single(frame => UpdateSlot(frame) == RareWeaponSlot);
            Assert.Equal((ushort)1, ReadRuneFrom101ByteEntry(weaponUpdate.Body[3..]));

            // Duplicate replay of the committed sequence must not consume the second rune.
            await RequestAsync(client, 0x039F, applyBody, ct, applySequence);

            // Fresh request with the same effect must be refused without consuming the remaining rune.
            await AssertRefusedAsync(client, BuildRequest(RareWeaponSlot, PeachRuneSlot), 0x11, ct);

            await client.SendAsync(0x0007, [], ct);
            await client.FenceAsync(ct);
        }

        // Reconnect: verify Rune=1 persisted in NOTI-0x000D, rune counts are intact, and item UID is unchanged.
        var (mId, ticket) = await server.IssueTicketAsync("rune-wire", ct);
        using (var reconnect = await server.ConnectAsync("reconnect-1", ct))
        {
            await reconnect.LoginAsync(mId, ticket, ct);
            await reconnect.SelectCharacterAsync(ct);
            var main = Assert.Single(reconnect.Frames, frame => frame.Is(0, 0x000D) && frame.Body[0] == 0);
            var weapon = MainEntry(main, RareWeaponSlot);
            Assert.Equal(RareWeapon, BinaryPrimitives.ReadInt32LittleEndian(weapon.AsSpan(2)));
            Assert.Equal((ushort)1, ReadRuneFrom101ByteEntry(weapon));
            Assert.Equal(1, EntryCount(main, PeachRuneSlot));
            Assert.Equal(2, EntryCount(main, RemoveRuneSlot));
            Assert.Equal(weaponUid, await WeaponUidAsync(server, ct));

            // Remove the effect using 2682371 (effect 0).
            var removeFrames = await RequestAsync(reconnect, 0x039F, BuildRequest(RareWeaponSlot, RemoveRuneSlot), ct);
            var removeAck = Assert.Single(removeFrames, frame => frame.Is(1, 0x039F));
            Assert.Equal(17, removeAck.Body.Length);
            Assert.Equal(1, removeAck.Body[0]);
            Assert.Equal(RareWeapon, BinaryPrimitives.ReadInt32LittleEndian(removeAck.Body.Slice(5, 4)));
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(removeAck.Body.Slice(9, 4)));
            Assert.Equal(RareWeaponSlot, BinaryPrimitives.ReadInt32LittleEndian(removeAck.Body.Slice(13, 4)));

            var clearedUpdate = removeFrames.Where(frame => frame.Is(0, 0x000E))
                .Single(frame => UpdateSlot(frame) == RareWeaponSlot);
            Assert.Equal((ushort)0, ReadRuneFrom101ByteEntry(clearedUpdate.Body[3..]));

            await reconnect.SendAsync(0x0007, [], ct);
            await reconnect.FenceAsync(ct);
        }

        // Second reconnect: verify Rune=0 persisted and removal rune decremented 2 -> 1.
        var (mId2, ticket2) = await server.IssueTicketAsync("rune-wire", ct);
        using var verify = await server.ConnectAsync("reconnect-2", ct);
        await verify.LoginAsync(mId2, ticket2, ct);
        await verify.SelectCharacterAsync(ct);
        var mainAfter = Assert.Single(verify.Frames, frame => frame.Is(0, 0x000D) && frame.Body[0] == 0);
        Assert.Equal((ushort)0, ReadRuneFrom101ByteEntry(MainEntry(mainAfter, RareWeaponSlot)));
        Assert.Equal(1, EntryCount(mainAfter, RemoveRuneSlot));
    }

    private static byte[] BuildRequest(int targetSlot, int runeSlot, byte noise = 0)
    {
        var body = new byte[22];
        if (noise != 0) Array.Fill(body, noise, 0, 14);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(14, 4), targetSlot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(18, 4), runeSlot);
        return body;
    }

    private static async Task<WireFrame[]> RequestAsync(WireClient client, ushort type, byte[] body,
        CancellationToken ct, ushort? replaySequence = null)
    {
        var count = client.Frames.Count();
        await client.SendAsync(type, body, ct, replaySequence);
        await client.FenceAsync(ct);
        return client.Frames.Skip(count).Where(frame => !frame.Is(1, WireClient.FenceType)).ToArray();
    }

    private static async Task AssertRefusedAsync(WireClient client, byte[] body, byte errorCode, CancellationToken ct)
    {
        var frame = Assert.Single(await RequestAsync(client, 0x039F, body, ct));
        Assert.True(frame.Is(1, 0x039F));
        Assert.Equal(new byte[] { 0, errorCode }, frame.Body.ToArray());
    }

    private static Task SeedAsync(CharacterizationHost server, CancellationToken ct) => server.ExecuteSqlAsync(
        $"""
        {SeedSlot(RareWeaponSlot, RareWeapon, 1, equipment: true, sealFlag: 0)}
        {SeedSlot(CommonWeaponSlot, CommonWeapon, 1, equipment: true, sealFlag: 0)}
        {SeedSlot(SealedWeaponSlot, RareWeapon, 1, equipment: true, sealFlag: 1)}
        {SeedSlot(ArmorSlot, Armor, 1, equipment: true, sealFlag: 0)}
        {SeedSlot(PeachRuneSlot, PeachRune, 2)}
        {SeedSlot(RemoveRuneSlot, RemoveRune, 2)}
        """, ct);

    private static string SeedSlot(short slot, int item, int count, bool equipment = false, byte sealFlag = 0)
    {
        var core = new byte[82];
        core[0] = equipment ? (byte)1 : (byte)2;
        BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(1), item);
        BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(5), equipment ? 0 : count);
        BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(21), -1);
        core[66] = 0xFF;
        if (equipment)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(10), 45);
            core[12] = sealFlag;
        }
        var kind = equipment ? "world" : "template";
        var id = equipment ? "last_insert_rowid()" : item.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"""
            INSERT INTO items(item_core) VALUES (X'{Convert.ToHexString(core)}');
            INSERT INTO item_slots(owner_scope, owner_id, list_type, slot_index, kind, id, core_uid, count)
            VALUES ('character', 1, 0, {slot}, '{kind}', {id}, last_insert_rowid(), {count});
            """;
    }

    private static async Task<long> WeaponUidAsync(CharacterizationHost server, CancellationToken ct)
    {
        await using var connection = new SqliteConnection($"Data Source={server.DatabasePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT core_uid FROM item_slots WHERE owner_scope='character' AND owner_id=1 AND list_type=0 AND slot_index={RareWeaponSlot}";
        return Assert.IsType<long>(await command.ExecuteScalarAsync(ct));
    }

    private static short UpdateSlot(WireFrame update) =>
        BinaryPrimitives.ReadInt16LittleEndian(update.Body.Slice(3, 2));

    // 101-byte inventory entry layout (GameInventoryDelivery.Write):
    // 0..1 slot, 2..5 itemId, 6..9 value, 10 attr, 11..12 dur, 13 seal, 14..17 card, 18 cardUp,
    // 19 ampType, 20..21 ampVal, 22..25 marker16, 26..42 chronicle(1+16), 43..46 expire,
    // 47..55 emblem(1+4+4), 56..57 rune.
    private static ushort ReadRuneFrom101ByteEntry(ReadOnlySpan<byte> entry) =>
        BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(56, 2));

    private static int EntryCount(WireFrame main, short slot) =>
        BinaryPrimitives.ReadInt32LittleEndian(MainEntry(main, slot).AsSpan(6));

    private static byte[] MainEntry(WireFrame main, short slot)
    {
        const int entrySize = 101;
        var items = main.Body[5..];
        for (var offset = 0; offset + entrySize <= items.Length; offset += entrySize)
        {
            if (BinaryPrimitives.ReadInt16LittleEndian(items[offset..]) == slot)
                return items.Slice(offset, entrySize).ToArray();
        }
        throw new InvalidDataException($"Main inventory snapshot omitted slot {slot}.");
    }
}
