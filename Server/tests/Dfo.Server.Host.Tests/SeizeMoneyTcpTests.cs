using System.Buffers.Binary;
using Dfo.Server.Testing;

namespace Dfo.Server.Host.Tests;

public sealed class SeizeMoneyTcpTests
{
    [PvfTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Seize_money_clears_on_either_boss_map(bool warp, bool reportAdds)
    {
        await using var host = await EndToEndHostHarness.StartAsync();
        await host.VerifySeizeMoneyAsync(warp, reportAdds);
    }
}

internal sealed partial class EndToEndHostHarness
{
    public async Task VerifySeizeMoneyAsync(bool warp, bool reportAdds)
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
            ushort? foreman = null;
            var bossFound = false;
            for (var i = 0; i < room.Body[18]; i++)
            {
                var offset = 19 + i * 21;
                var code = BinaryPrimitives.ReadInt32LittleEndian(room.Body.AsSpan(offset + 8));
                if (code == 56631) foreman = BinaryPrimitives.ReadUInt16LittleEndian(room.Body.AsSpan(offset + 6));
                if (step >= 7 && code != 69275 && !reportAdds) continue;
                var death = new byte[62];
                BinaryPrimitives.WriteUInt32LittleEndian(death,
                    BinaryPrimitives.ReadUInt16LittleEndian(room.Body.AsSpan(offset + 6)));
                if (step >= 7 && code != 69275)
                {
                    Assert.True(bossFound);
                    BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4), ushort.MaxValue);
                }
                await SendAsync(0x0027, death);
                if (code == 69275) bossFound = true;
            }
            if (step >= 7)
            {
                Assert.True(bossFound);
                var replies = new HashSet<ushort>();
                var ingots = 0;
                while (true)
                {
                    var frame = await ReadGameFrameAsync(stream, timeout.Token);
                    if (frame.Command != 0) continue;
                    if (frame.Type == 0x001F) break;
                    if (frame.Type != 0x0026) continue;
                    var actor = BinaryPrimitives.ReadUInt16LittleEndian(frame.Body);
                    Assert.True(replies.Add(actor));
                    if (actor != foreman) continue;
                    for (var n = 0; n < frame.Body[2]; n++)
                        if (BinaryPrimitives.ReadInt32LittleEndian(frame.Body.AsSpan(5 + 48 * n)) == 10089565)
                            ingots += BinaryPrimitives.ReadInt32LittleEndian(frame.Body.AsSpan(10 + 48 * n));
                }
                Assert.Equal((int)room.Body[18], replies.Count);
                Assert.Equal(warp && reportAdds ? 4 : 0, ingots);
                if (warp)
                {
                    // A delayed or duplicated foreman report cannot pay again after the clear.
                    var duplicate = new byte[62];
                    var last = Assert.IsType<ushort>(foreman);
                    BinaryPrimitives.WriteUInt32LittleEndian(duplicate, last);
                    await SendAsync(0x0027, duplicate);
                    var ack = await ReadUntilAsync(stream, 0, 0x0026);
                    Assert.Equal(last, BinaryPrimitives.ReadUInt16LittleEndian(ack.Body));
                    Assert.Equal(0, ack.Body[2]);
                }
                break;
            }
            await SendAsync(0x002D, MoveBody((byte)(step + 1)));
        }
        await SendAsync(0x002E, new byte[53]);
        _ = await ReadUntilAsync(stream, 0, 0x0023);
        await SendAsync(0x002A, []);
        Assert.Equal(new byte[] { 1 }, (await ReadUntilAsync(stream, 1, 0x002A)).Body);
    }
}
