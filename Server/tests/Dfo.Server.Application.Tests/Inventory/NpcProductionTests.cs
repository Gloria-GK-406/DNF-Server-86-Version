using System.Buffers.Binary;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Networking;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game.CompoundItem;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class NpcProductionTests
{
    private static ShopFixture Fixture()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        return new(s =>
        {
            s.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>();
            s.AddSingleton<INpcShopDefinitionSource, PvfNpcShopDefinitionSource>();
        }, useArchive: true);
    }

    private static ValueTask Send(ShopFixture f, int recipe, ushort count, ushort sequence, byte mode = 1)
    {
        byte[] body = [0, 0, 0, 0, mode, 0, 0, 0, 1];
        BinaryPrimitives.WriteInt32LittleEndian(body, recipe);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5), count);
        return EffectRequestTransport.SendRaw(f, new GameMessageMetadata(1, 0x19, 0, sequence), body);
    }

    [SkippableFact]
    public async Task Production_debits_split_materials_and_gold_once_and_projects_the_balance()
    {
        using var f = Fixture();
        await f.Seed(140, 3151, 1, 3);
        await f.Seed(3, 3151, 6, 3);
        await Send(f, 5074, 3, 7);
        var receipt = Assert.Single(f.Sender.Messages.OfType<CompoundItemResponse>()).Receipt;
        Assert.NotNull(receipt);
        Assert.Equal(3, receipt.Consumed.Sum(x => x.Count));
        Assert.All(receipt.Consumed, x => Assert.Equal(3151, x.ItemId));
        Assert.Contains(f.Sender.Batches.SelectMany(b => b.Frames), frame =>
            frame[0] == 0 && BitConverter.ToUInt16(frame, 1) == 0x0E && frame[15] == 0
            && BitConverter.ToUInt16(frame, 18) == 0 && BitConverter.ToInt32(frame, 24) == 99400);
        await Send(f, 5074, 3, 7);
        Assert.Equal(99400, f.Gold);
        Assert.Equal(4, f.Count(3151));
        Assert.Equal(3, f.Count(3153));
        Assert.Equal(0, f.Count(5074));
    }

    [SkippableFact]
    public async Task All_Roger_menu_entries_charge_the_declared_fee_and_material_without_a_drawing()
    {
        using var f = Fixture();
        async Task Check(int recipe, int input, int cost, int gold, int product, ushort times = 1)
        {
            var balance = f.Gold;
            if (recipe != 5102) await f.Seed(140, input, cost * times + 1, 3);
            var before = f.Count(input);
            await Send(f, recipe, times, EffectRequestTransport.FreshSequence(f));
            Assert.NotNull(f.Sender.Messages.OfType<CompoundItemResponse>().Last().Receipt);
            Assert.Equal(balance - gold * times, f.Gold);
            Assert.Equal(before - cost * times, f.Count(input));
            Assert.Equal((int)times, f.Count(product));
        }

        int[] fees = [50, 200, 1000, 1400];
        (int Raw, int First)[] tiers = [(3030, 3134), (3028, 3138), (3142, 3143),
            (3027, 3147), (3151, 3152), (3156, 3157)];
        var id = 5057;
        foreach (var (raw, first) in tiers)
            for (var i = 0; i < fees.Length; i++)
                await Check(id++, raw, 1, fees[i], first + i);
        foreach (var (raw, product) in new[] { (3021, 3168), (3022, 3169), (3023, 3172), (3020, 3173), (3019, 3174) })
            await Check(id++, raw, 1, 1000, product);
        await Check(5101, 3228, 10, 1500, 3241, 10);
        await Check(5102, 3241, 10, 2500, 3240);
    }

    [SkippableFact]
    public async Task Full_material_bag_rolls_back_gold_and_material_and_leaving_town_blocks_processing()
    {
        using var f = Fixture();
        await f.Seed(121, 3019, 2, 3);
        for (var slot = 122; slot <= 176; slot++) await f.Seed(slot, 3151, 1, 3);
        for (var slot = 3; slot <= 8; slot++) await f.Seed(slot, 3151, 1, 3);
        await Send(f, 5085, 1, 7);
        var failure = Assert.Single(f.Sender.Messages.OfType<CompoundItemResponse>());
        Assert.Null(failure.Receipt);
        Assert.Equal(0x04, failure.Error);
        Assert.Equal(100000, f.Gold);
        Assert.Equal(2, f.Count(3019));
        Assert.Equal(0, f.Count(3174));

        await f.Seed(122, 3151, 0, 3);
        TestGameplay.Run(f.Services, () => f.Services.GetRequiredService<ITownAreaDomainService>()
            .LeaveExact(f.Session, TownAreaDepartureReason.DungeonEntry));
        await Send(f, 5085, 1, 8);
        Assert.Equal(2, f.Sender.Messages.OfType<CompoundItemResponse>().Count(x => x.Receipt is null));
        Assert.Equal(100000, f.Gold);
        Assert.Equal(2, f.Count(3019));
        Assert.Equal(0, f.Count(3174));
    }

    [SkippableFact]
    public async Task No_gold_no_material_wrong_mode_and_unlisted_templates_cannot_spend()
    {
        using var f = Fixture();
        await f.Seed(140, 3019, 101, 3);
        await f.Seed(101, 5085, 1);
        await Send(f, 5085, 101, 7);
        await Send(f, 5074, 1, 8);
        await Send(f, 101, 1, 9, 0);
        await Send(f, 3174, 1, 10);
        await Send(f, 5092, 1, 11);
        await Send(f, 5085, 1001, 12);
        var responses = f.Sender.Messages.OfType<CompoundItemResponse>().ToArray();
        Assert.Equal(6, responses.Length);
        Assert.All(responses, x => Assert.Null(x.Receipt));
        Assert.Equal(100000, f.Gold);
        Assert.Equal(101, f.Count(3019));
        Assert.Equal(1, f.Count(5085));
        Assert.Equal(0, f.Count(3174));
    }
}
