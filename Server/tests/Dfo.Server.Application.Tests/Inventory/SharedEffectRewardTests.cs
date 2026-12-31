using System.Buffers.Binary;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class SharedEffectRewardTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(94998, 0)]
    [InlineData(94999, 1)]
    [InlineData(99998, 1)]
    [InlineData(99999, 2)]
    public void Draw_selects_the_same_row_for_reward_and_animation(int draw, byte expected)
    {
        SharedEffectRow[] rows = [new(0, 94999, 10), new(1, 5000, 11), new(2, 1, 12)];
        var row = ItemUseEffectRuleService.SelectSharedEffect(rows, _ => draw);
        Assert.Equal(expected, row.Selector);
        Assert.Equal(10 + expected, row.PoolId);
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Full_materials_tab_rolls_back_debit_and_does_not_send_animation()
    {
        using var shop = new CeraShopFixture(useArchive: true);
        var host = shop.Host;
        await host.Seed(65, 10004383, 2);
        // Empty quick slots can receive grants before the regular bag.
        for (int slot = 3; slot <= 8; slot++) await host.Seed(slot, 2680401, 1);
        for (int slot = 66; slot <= 96; slot++) await host.Seed(slot, 2680401, 1);
        for (int slot = 121; slot <= 152; slot++) await host.Seed(slot, 3, 1, 3);
        var body = new byte[6];
        BinaryPrimitives.WriteInt32LittleEndian(body, 10004383);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), 65);
        await EffectRequestTransport.SendRaw(host, new(1, 0xFB, 0, 1), body);
        Assert.Equal(2, host.Count(10004383));
        Assert.Equal(0, host.Count(10004385));
        Assert.Single(host.Sender.Messages);
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Archive_tables_resolve_referenced_boosters()
    {
        using var shop = new CeraShopFixture(useArchive: true);
        var source = shop.Host.Services.GetRequiredService<IItemUseRuleDefinitionSource>();
        var packages = shop.Host.Services.GetRequiredService<IPackageOpeningRuleService>();
        int[] ids = [2749713, 2749714, 10002252, 10002497, 10002626, 10002627, 10002628, 10002869, 10003865,
            10004383, 10005486, 2682576, 2682766, 2682972, 2683281, 2683301, 2683404, 2683700, 2683928, 10007680,
            10008398, 10008399, 10008554, 490700145, 490002124, 490700358, 490700626, 490700627];
        var all = new List<SharedEffectRow>();
        foreach (var id in ids)
        {
            var rule = await source.GetAsync(id, default);
            Assert.True(rule is { IsReadable: true, IsConsumedOnUse: true, SharedEffectRows.Count: > 0 }, id.ToString());
            all.AddRange(rule.SharedEffectRows);
            Assert.Equal(0, ItemUseEffectRuleService.SelectSharedEffect(rule.SharedEffectRows, _ => 0).Selector);
            Assert.Equal(rule.SharedEffectRows[^1], ItemUseEffectRuleService.SelectSharedEffect(rule.SharedEffectRows, total => total - 1));
        }
        Assert.Equal(95, all.Count);
        var pools = all.Select(r => r.PoolId).Where(x => x > 0).Distinct().ToArray();
        Assert.Equal(47, pools.Length);
        foreach (var id in pools)
        {
            var pool = await packages.DefinitionAsync(id, OpeningPackageKind.Package, default);
            Assert.NotEmpty(pool.Pools);
            Assert.False(pool.UsesSeriaLuck);
        }
    }

    [Dfo.Server.Testing.PvfTheory]
    [InlineData(2682766, 101000, 98999, 2, -1)]
    [InlineData(2682766, 101000, 99000, 3, 2682783)]
    [InlineData(2682766, 101000, 100999, 3, 2682783)]
    [InlineData(2683281, 98000, 97949, 3, 2683297)]
    [InlineData(2683281, 98000, 97950, 4, 2683298)]
    [InlineData(2683281, 98000, 97999, 4, 2683298)]
    public async Task Unusual_totals_keep_the_last_reward(int item, long expectedTotal, long draw, byte selector, int pool)
    {
        using var shop = new CeraShopFixture(useArchive: true);
        var source = shop.Host.Services.GetRequiredService<IItemUseRuleDefinitionSource>();
        var rule = await source.GetAsync(item, default);
        var row = ItemUseEffectRuleService.SelectSharedEffect(rule!.SharedEffectRows, total =>
        {
            Assert.Equal(expectedTotal, total);
            return draw;
        });
        Assert.Equal(selector, row.Selector);
        Assert.Equal(pool, row.PoolId);
    }

    [Dfo.Server.Testing.PvfTheory]
    [InlineData(10002497)]
    [InlineData(2682766)]
    [InlineData(2683281)]
    public async Task Shared_request_settles_once(int item)
    {
        using var shop = new CeraShopFixture(useArchive: true);
        var host = shop.Host;
        await host.Seed(65, item, 2);
        var body = new byte[6];
        BinaryPrimitives.WriteInt32LittleEndian(body, item);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), 65);
        for (int i = 0; i < 2; i++)
            await EffectRequestTransport.SendRaw(host, new(1, 0xFB, 0, 1), body);
        Assert.Equal(1, host.Count(item));
        if (item == 10002497) Assert.Equal(1, host.Count(10002498) + host.Count(10002499));
        Assert.Equal(0, host.Count(10002500));
    }
}
