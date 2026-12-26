using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Protocol.Game.Dungeons;
using System.Buffers.Binary;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Networking.Tests.Characterization;

[Collection(CharacterizationCollection.Name)]
public sealed class PlayerDropWireTests
{
    [PvfFact]
    public async Task Drop_and_pick_up_through_the_live_protocol()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(new(), ct);
        using var player = await server.EnterWorldAsync("player-drop", "drop", "Drop", ct,
            () => server.ExecuteSqlAsync("UPDATE character_stats SET carried_gold=10000 WHERE character_id=1;" + SeedSlot(60, 10018, 1, true, amplify: 2) + SeedSlot(160, 3242, 20), ct));
        var runs = server.Services.GetRequiredService<IDungeonRunEntryDomainService>();
        var cell = new MazeCell(0, 0);
        var next = new MazeCell(1, 0);
        var boss = new MazeCell(2, 0);
        var layout = new DungeonLayout(33, 0, 3, 1, cell, boss, 4801, 9,
            new Dictionary<MazeCell, DungeonCellDefinition>
            {
                [cell] = DungeonCellDefinition.Fixed(4801), [next] = DungeonCellDefinition.Fixed(4802),
                [boss] = DungeonCellDefinition.Fixed(4803)
            });
        var seed = new DungeonCellSeed(cell, 4801, 1, [], []);
        var runId = DungeonRunId.New();
        await TestGameplay.RunAsync(server.Services, () => TestUseCase.RunAsync(server.Services, () =>
            ValueTask.FromResult(runs.PreparePartyEntry([new(new(1), new(1), 0, true)], layout, 0, seed, runId, DateTimeOffset.UtcNow))));
        var selected = server.Services.GetRequiredService<ISelectedSessionDomainService>().FindByCharacter(new(1));
        Assert.NotNull(selected);
        await TestGameplay.RunAsync(server.Services, () =>
        {
            server.Services.GetRequiredService<DungeonRunDeliveryRegistry>().Register(runId, [selected]);
            return Task.CompletedTask;
        });
        await player.SendAsync(0x0025, new byte[8], ct);
        await player.FenceAsync(ct);
        Assert.Contains(new CharacterId(1), runs.Find(new CharacterId(1))!.ReadyParticipants);
        await player.SendAsync(0x002F, Convert.FromHexString("7700C2000000006400000000"), ct);
        Assert.Equal(Convert.FromHexString("0100000064000000"), (await player.ReadUntilAsync(f => f.Is(1, 0x002F), ct)).Body.ToArray());
        var notice = (await player.ReadUntilAsync(f => f.Is(0, 0x0028), ct)).Body.ToArray();
        Assert.Equal(112, notice.Length);
        Assert.Single(await server.QueryAsync("SELECT * FROM player_drop_custody WHERE item_count=100 AND kind='gold'", ct));
        foreach (var target in new[] { next, cell, next, cell })
        {
            await TestGameplay.RunAsync(server.Services, () =>
            {
                var version = runs.Find(new CharacterId(1))!.RoomVersion;
                Assert.NotNull(runs.TryMove(new(1), runId, version, target,
                    target == next ? DungeonCellSeed.CompleteEmpty(next, 4802) : null));
                return Task.CompletedTask;
            });
            await player.SendAsync(0x0025, new byte[8], ct);
            await player.FenceAsync(ct);
            var current = runs.Find(new CharacterId(1))!;
            Assert.Contains(new CharacterId(1), current.ReadyParticipants);
            if (target == cell)
                Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(6)),
                    Assert.Single(current.CurrentCellState.GroundItems).Number);
        }
        Assert.Single(player.Frames, f => f.Is(0, 0x0028));
        await player.SendAsync(0x002B, notice[6..8], ct);
        Assert.Equal(1, (await player.ReadUntilAsync(f => f.Is(1, 0x002B), ct)).Body[0]);
        Assert.Empty(await server.QueryAsync("SELECT * FROM player_drop_custody", ct));
        Assert.Single(await server.QueryAsync("SELECT * FROM character_stats WHERE character_id=1 AND carried_gold=10000", ct));

        foreach (var (slot, itemId, amount) in new[] { (60, 10018, 1), (160, 3242, 3) })
        {
            var before = Assert.Single(await server.QueryAsync($"SELECT core_uid,hex(item_core) FROM item_slots JOIN items ON core_uid=item_uid WHERE slot_index={slot} AND list_type=0", ct));
            var request = Convert.FromHexString("7700C2000000000000000000");
            BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(5), (ushort)slot);
            BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(7), amount);
            await player.SendAsync(0x002F, request, ct);
            var ack = (await player.ReadUntilAsync(f => f.Is(1, 0x002F), ct)).Body.ToArray();
            Assert.True(ack[0] == 1, $"Drop {itemId}: {Convert.ToHexString(ack)}");
            var entry = (await player.ReadUntilAsync(f => f.Is(0, 0x0028), ct)).Body.ToArray();
            Assert.Equal(itemId, BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(10)));
            if (amount == 3)
                Assert.Single(await server.QueryAsync("SELECT * FROM item_slots WHERE id=3242 AND count=17", ct));
            await player.SendAsync(0x002B, entry[6..8], ct);
            Assert.Equal(1, (await player.ReadUntilAsync(f => f.Is(1, 0x002B), ct)).Body[0]);
            Assert.Empty(await server.QueryAsync("SELECT * FROM player_drop_custody", ct));
            if (amount == 1)
                Assert.Equal(before, Assert.Single(await server.QueryAsync($"SELECT core_uid,hex(item_core) FROM item_slots JOIN items ON core_uid=item_uid WHERE core_uid={before[0]}", ct)));
            else Assert.Single(await server.QueryAsync("SELECT * FROM item_slots WHERE id=3242 AND count=20", ct));
        }

        await player.SendAsync(0x002F, Convert.FromHexString("7700C2000000006400000000"), ct);
        await player.ReadUntilAsync(f => f.Is(0, 0x0028), ct);
        await player.SendAsync(0x002F, Convert.FromHexString("7700C20000A0001500000000"), ct);
        Assert.Equal(0, (await player.ReadUntilAsync(f => f.Is(1, 0x002F), ct)).Body[0]);
        Assert.Single(await server.QueryAsync("SELECT * FROM item_slots WHERE id=3242 AND count=20", ct));
        await player.SendAsync(0x002F, Convert.FromHexString("7700C20000A0001400000000"), ct);
        await player.ReadUntilAsync(f => f.Is(0, 0x0028), ct);
        Assert.Empty(await server.QueryAsync("SELECT * FROM item_slots WHERE id=3242", ct));
        var gear = Assert.Single(await server.QueryAsync(
            "SELECT slot_index,core_uid FROM item_slots JOIN items ON core_uid=item_uid WHERE list_type=0 AND substr(item_core,2,4)=X'22270000'", ct));
        var equipmentDrop = Convert.FromHexString("7700C2000000000100000000");
        BinaryPrimitives.WriteUInt16LittleEndian(equipmentDrop.AsSpan(5), Convert.ToUInt16(gear[0]));
        await player.SendAsync(0x002F, equipmentDrop, ct);
        await player.ReadUntilAsync(f => f.Is(0, 0x0028), ct);
        var mailBefore = await server.QueryAsync("SELECT message_id FROM mailbox_messages ORDER BY message_id", ct);
        var drops = server.Services.GetRequiredService<IPlayerDropDomainService>();
        Task<int> DestroyExpiredDropsAsync() => TestGameplay.RunAsync(server.Services, () =>
            TestUseCase.RunAsync(server.Services, () => drops.DestroyExpiredDropsAsync(ct)));
        Assert.Equal(0, await DestroyExpiredDropsAsync());
        await TestGameplay.RunAsync(server.Services, () =>
        {
            Assert.True(server.Services.GetRequiredService<IDungeonRunDepartureDomainService>().End(new(1), runId));
            return Task.CompletedTask;
        });
        Assert.Equal(3, await DestroyExpiredDropsAsync());
        Assert.Equal(mailBefore, await server.QueryAsync("SELECT message_id FROM mailbox_messages ORDER BY message_id", ct));
        Assert.Empty(await server.QueryAsync($"SELECT * FROM items WHERE item_uid={gear[1]}", ct));
        Assert.Empty(await server.QueryAsync("SELECT * FROM item_slots WHERE id=3242", ct));
        Assert.Single(await server.QueryAsync("SELECT * FROM character_stats WHERE character_id=1 AND carried_gold=9900", ct));
        Assert.Equal(0, await DestroyExpiredDropsAsync());
        Assert.Empty(await server.QueryAsync("SELECT * FROM player_drop_custody", ct));
    }

    [PvfFact]
    public async Task Party_sees_one_drop_but_only_the_owner_can_claim_it() => await PartyDropAsync(false);

    [PvfFact]
    public async Task Late_loading_peer_receives_one_drop_on_initial_load() => await PartyDropAsync(true);

    private static async Task PartyDropAsync(bool late)
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(new(), ct);
        var (player, peer) = await CharacterizationSteps.TwoPlayersInTownAsync(server, ct,
            () => server.ExecuteSqlAsync("UPDATE character_stats SET carried_gold=10000;", ct));
        using var leader = player;
        using var member = peer;
        await CharacterizationSteps.FormPartyAsync(player, peer, ct);
        var runs = server.Services.GetRequiredService<IDungeonRunEntryDomainService>();
        var cell = new MazeCell(0, 0);
        var layout = new DungeonLayout(33, 0, 1, 1, cell, cell, 4801, 9,
            new Dictionary<MazeCell, DungeonCellDefinition> { [cell] = DungeonCellDefinition.Fixed(4801) });
        var seed = new DungeonCellSeed(cell, 4801, 1, [], []);
        var runId = DungeonRunId.New();
        await TestGameplay.RunAsync(server.Services, () => TestUseCase.RunAsync(server.Services, () =>
            ValueTask.FromResult(runs.PreparePartyEntry([new(new(1), new(1), 0, true), new(new(2), new(2), 1, false)], layout, 0, seed, runId, DateTimeOffset.UtcNow))));
        var selected = server.Services.GetRequiredService<ISelectedSessionDomainService>().FindByCharacter(new(1));
        var second = server.Services.GetRequiredService<ISelectedSessionDomainService>().FindByCharacter(new(2));
        Assert.NotNull(selected);
        Assert.NotNull(second);
        await TestGameplay.RunAsync(server.Services, () =>
        {
            server.Services.GetRequiredService<DungeonRunDeliveryRegistry>().Register(runId, [selected, second]);
            return Task.CompletedTask;
        });
        await player.SendAsync(0x0025, new byte[8], ct);
        if (!late) await peer.SendAsync(0x0025, new byte[8], ct);
        await CharacterizationSteps.FenceAllAsync(ct, player, peer);
        Assert.Contains(new CharacterId(1), runs.Find(new CharacterId(1))!.ReadyParticipants);
        await player.SendAsync(0x002F, Convert.FromHexString("7700C2000000006400000000"), ct);
        var notice = (await player.ReadUntilAsync(f => f.Is(0, 0x0028), ct)).Body.ToArray();
        await peer.FenceAsync(ct);
        if (late)
        {
            Assert.DoesNotContain(peer.Frames, f => f.Is(0, 0x0028));
            await peer.SendAsync(0x0025, new byte[8], ct);
            await peer.FenceAsync(ct);
        }
        Assert.Equal(notice, Assert.Single(peer.Frames, f => f.Is(0, 0x0028)).Body.ToArray());
        await peer.SendAsync(0x002B, notice[6..8], ct);
        await peer.FenceAsync(ct);
        Assert.Equal(0, Assert.Single(peer.Frames, f => f.Is(1, 0x002B)).Body[0]);
        Assert.Single(await server.QueryAsync("SELECT * FROM player_drop_custody", ct));
        await player.SendAsync(0x002B, notice[6..8], ct);
        Assert.Equal(1, (await player.ReadUntilAsync(f => f.Is(1, 0x002B), ct)).Body[0]);
        await peer.FenceAsync(ct);
        Assert.Single(peer.Frames, f => f.Is(0, 0x0027));
        Assert.Empty(await server.QueryAsync("SELECT * FROM player_drop_custody", ct));
    }

    private static string SeedSlot(short slot, int item, int count, bool equipment = false,
        byte level = 3, byte amplify = 0, byte forge = 0)
    {
        // These pre-existing items enter through the ordinary character selection load.
        var core = new byte[82];
        core[0] = equipment ? (byte)1 : (byte)3;
        BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(1), item);
        BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(5), equipment ? 0 : count);
        BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(21), -1);
        core[66] = 0xFF;
        if (equipment)
        {
            core[9] = level;
            BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(10), 45);
            core[18] = amplify;
            BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(19), amplify == 0 ? (ushort)0 : (ushort)5);
            core[71] = forge;
        }
        var kind = equipment ? "world" : "template";
        var id = equipment ? "last_insert_rowid()" : item.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"""
            INSERT INTO items(item_core) VALUES (X'{Convert.ToHexString(core)}');
            INSERT INTO item_slots(owner_scope, owner_id, list_type, slot_index, kind, id, core_uid, count)
            VALUES ('character', 1, 0, {slot}, '{kind}', {id}, last_insert_rowid(), {count});
            """;
    }

}
