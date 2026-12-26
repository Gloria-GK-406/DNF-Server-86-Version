using System.Buffers.Binary;
using Dfo.Server.Testing;

namespace Dfo.Server.Host.Tests;

public sealed class SeizeMoneyTcpTests
{
    [PvfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Seize_money_clears_on_either_boss_map(bool warp)
    {
        await using var host = await EndToEndHostHarness.StartAsync();
        await host.VerifySeizeMoneyAsync(warp);
    }
}

internal sealed partial class EndToEndHostHarness
{
    public async Task VerifySeizeMoneyAsync(bool warp)
    {
        using var client = await OpenGuildRepresentativePlayerAsync("seize-money-player", register: true);
        var stream = client.GetStream();
        await CreateGuildFixtureCharactersAsync(stream, "GoldTest");
        await using (var db = await OpenFixtureDatabaseAsync())
        {
            await using var seed = db.CreateCommand();
            seed.CommandText = """
                UPDATE characters SET exp=1046561640,level=86,highest_level=86,tutorial_completed=1,
                    town_id=2,area_id=7,pos_x=500,pos_y=210 WHERE name='GoldTest';
                INSERT INTO character_invisible_flags(character_id,slot_index,flag_value)
                    SELECT character_id,13505,1 FROM characters WHERE name='GoldTest';
                """;
            Assert.Equal(2, await seed.ExecuteNonQueryAsync(timeout.Token));
        }
        await SelectGuildFixtureCharacterAsync(stream, 0, 2);
        ushort sequence = 3;
        async Task SendAsync(ushort type, byte[] body) =>
            await stream.WriteAsync(EncodeGameClientFrame(1, type, body, sequence++), timeout.Token);

        await SendAsync(0x000F, [0, 0]);
        Assert.Equal(new byte[] { 1 }, (await ReadUntilAsync(stream, 1, 0x000F)).Body);
        var select = new byte[15];
        BinaryPrimitives.WriteInt32LittleEndian(select, 2011);
        select[4] = 1;
        await SendAsync(0x0010, select);
        for (byte step = 0; ; step++)
        {
            GameFrame room;
            do
            {
                room = await ReadGameFrameAsync(stream, timeout.Token);
                Assert.False(room.Command == 1 && room.Type is 0x0010 or 0x002D && room.Body[0] == 0,
                    $"Entry or move refused at step {step}: {Convert.ToHexString(room.Body)}");
            } while (room.Command != 0 || room.Type != 0x001D);
            if (step == 8) AssertMap(room, 7, 1, 17146);
            else AssertMap(room, step, 17129 + step);
            await SendAsync(0x0025, new byte[8]);
            _ = await ReadUntilAsync(stream, 0, 0x001E);
            if (step == 7 && warp)
            {
                await SendAsync(0x002D, MoveBody(7, 1));
                continue;
            }
            var bossFound = false;
            for (var i = 0; i < room.Body[18]; i++)
            {
                var offset = 19 + i * 21;
                var code = BinaryPrimitives.ReadInt32LittleEndian(room.Body.AsSpan(offset + 8));
                if (step >= 7 && code != 69275) continue;
                var death = new byte[62];
                BinaryPrimitives.WriteUInt32LittleEndian(death,
                    BinaryPrimitives.ReadUInt16LittleEndian(room.Body.AsSpan(offset + 6)));
                await SendAsync(0x0027, death);
                if (code == 69275) bossFound = true;
            }
            if (step >= 7)
            {
                Assert.True(bossFound);
                break;
            }
            await SendAsync(0x002D, MoveBody((byte)(step + 1)));
        }
        _ = await ReadUntilAsync(stream, 0, 0x001F);
        await SendAsync(0x002E, new byte[53]);
        _ = await ReadUntilAsync(stream, 0, 0x0023);
        await SendAsync(0x002A, []);
        Assert.Equal(new byte[] { 1 }, (await ReadUntilAsync(stream, 1, 0x002A)).Body);
    }
}
