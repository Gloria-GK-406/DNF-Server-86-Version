using Dfo.Server.Protocol.Game.QuizBox;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public class QuizBoxTests
{
    [Dfo.Server.Testing.PvfFact]
    public async Task All_declared_reward_rows_can_be_prepared()
    {
        using var shop = new CeraShopFixture(useArchive: true);
        var rules = shop.Host.Services.GetRequiredService<IPackageOpeningRuleService>();
        foreach (var id in Enumerable.Range(2749729, 6))
        {
            var pool = await rules.DefinitionAsync(id, OpeningPackageKind.Package, default);
            var choices = Assert.Single(pool.Pools).Choices;
            var grants = await rules.PrepareAsync(choices.Select(c => c.Reward).ToArray(), shop.Host.Clock.GetUtcNow(), default);
            Assert.Equal(choices.Length, grants.Length);
        }
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task No_open_or_failed_inventory_write_keeps_box()
    {
        using var shop = new CeraShopFixture(useArchive: true);
        var host = shop.Host;
        await host.Seed(65, 2749721, 3);
        var data = Convert.FromHexString("000000000000000000000000000019F529004100");
        byte[] answer = [..data, 255, 255, 255, 255];
        await EffectRequestTransport.SendRaw(host, new(1, 0x03AB, 0, 5), answer);
        Assert.Equal(3, host.Count(2749721));
        await EffectRequestTransport.SendRaw(host, new(1, 0x03AA, 0, 6), data);
        host.Sql("CREATE TRIGGER fail_quiz BEFORE INSERT ON item_slots BEGIN SELECT RAISE(ABORT,'reward'); END");
        await EffectRequestTransport.SendRaw(host, new(1, 0x03AB, 0, 7), answer);
        Assert.Equal(3, host.Count(2749721));
        host.Sql("DROP TRIGGER fail_quiz");
        await EffectRequestTransport.SendRaw(host, new(1, 0x03AB, 0, 8), answer);
        Assert.Equal(3, host.Count(2749721));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Answer_must_use_the_original_slot_even_for_identical_boxes()
    {
        using var shop = new CeraShopFixture(useArchive: true);
        var host = shop.Host;
        await host.Seed(65, 2749721, 3);
        await host.Seed(66, 2749721, 3);
        var data = Convert.FromHexString("000000000000000000000000000019F529004100");
        await EffectRequestTransport.SendRaw(host, new(1, 0x03AA, 0, 6), data);
        Assert.Single(host.Sender.Messages.OfType<QuizOpenResponse>());
        byte[] answer = [..data, 255, 255, 255, 255];
        answer[18] = 66;
        await EffectRequestTransport.SendRaw(host, new(1, 0x03AB, 0, 7), answer);
        Assert.Equal(6, host.Count(2749721));
        answer[18] = 65;
        await EffectRequestTransport.SendRaw(host, new(1, 0x03AB, 0, 8), answer);
        Assert.Equal(5, host.Count(2749721));
    }

    [Dfo.Server.Testing.PvfTheory]
    [InlineData(2749721, true, 2749729)]
    [InlineData(2749721, false, 2749730)]
    [InlineData(2749722, true, 2749731)]
    [InlineData(2749722, false, 2749732)]
    [InlineData(2749723, true, 2749733)]
    [InlineData(2749723, false, 2749734)]
    public async Task Settlement_uses_declared_pool_once(int item, bool correct, int pool)
    {
        using var shop = new CeraShopFixture(useArchive:true);
        var host = shop.Host;
        var content = host.Services.GetRequiredService<IPackageOpeningDefinitionSource>();
        var box = await content.GetAsync(item, default);
        var definition = await content.GetAsync(pool, default);
        Assert.Empty(definition!.Diagnostics);
        Assert.Equal(pool, correct ? box!.QuizPools!.Value.Correct : box!.QuizPools!.Value.Incorrect);
        await host.Seed(65,item,3);
        var data = Convert.FromHexString("000000000000000000000000000019F529004100");
        BitConverter.GetBytes(item).CopyTo(data,14);
        await EffectRequestTransport.SendRaw(host, new(1,0x03AA,0,6),data);
        var response = Assert.Single(host.Sender.Messages.OfType<QuizOpenResponse>());
        var frame = shop.Encode(response);
        Assert.Equal(24,frame.Length);
        Assert.Equal(1,frame[15]);
        Assert.Equal(3,host.Count(item));
        var answer = correct ? BitConverter.ToInt32(frame,20) ^ host.Session.CharacterId.Value : -1;
        byte[] submit = [..data, ..BitConverter.GetBytes(answer)];
        await EffectRequestTransport.SendRaw(host, new(1,0x03AB,0,7),[..data,0,0,0,128]);
        Assert.Equal(3,host.Count(item));
        await EffectRequestTransport.SendRaw(host, new(1,0x03AB,0,8),submit);
        Assert.Equal(2,host.Count(item));
        Assert.Contains(definition.Pools.Single().Choices, x => host.Count(x.Reward.ItemId) > 0);
        await EffectRequestTransport.SendRaw(host, new(1,0x03AB,0,9),submit);
        Assert.Equal(2,host.Count(item));
    }
}
