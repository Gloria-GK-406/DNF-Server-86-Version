using Dfo.Server.Abstractions.Events;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfActivityArchiveTests
{
    [SkippableFact]
    public async Task The_supported_archive_resolves_existing_activities_without_promoting_historical_boxes()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var index = new PvfActivityStackableIndex(provider);
        var count = await index.WarmAsync(default);
        Assert.True(count > 0);
        var vine = Assert.IsType<BeanstalkItems>(new PvfBeanstalkItemContentSource(index).Load());
        Assert.Equal(new BeanstalkItems(490001021, 490001020), vine);
        var potion = await new PvfItemUseRuleDefinitionSource(provider).GetAsync(vine.PotionId, default);
        Assert.True(potion!.IsReadable);
        Assert.DoesNotContain(index.Find("[Red envelope item]"),
            item => item.ItemId == 490000327 && PvfStackableExtensions.LegacyBeanstalk(item.Extension));
        var battle = Assert.IsType<JewelryBattleContent>(new PvfJewelryBattleContentSource(provider, index).Load());
        Assert.Equal(490003589, battle.FragmentId);
        Assert.Equal(490003590, battle.TicketId);
        var tickets = Assert.IsType<SnorkelingDefinition>(new PvfSnorkelingContentSource(provider, index).Load());
        Assert.Equal([490002340, 490002341, 490002342], tickets.Phases.OrderBy(p => p.Key).Select(p => p.Value.ChanceTicket));
        Assert.Equal(490002425, tickets.Upgrade);
        Assert.Equal([490002428, 490002430, 490002432], tickets.Phases.OrderBy(p => p.Key).Select(p => p.Value.MainOffer));
        Assert.Equal([350, 600, 45, 5], tickets.Outfitted.FishWeightsByLevel[4].ToArray());
        Assert.Equal(new SnorkelingReward(490002353, 1), tickets.Outfitted.Rewards[4]);
        var boxes = new PvfBingoNativeDefinitionSource(provider, index).BoxItemIds;
        Assert.Equal([10000104, 10000105, 10000106, 10000107, 10000108], boxes.ToArray());
        var balloons = Assert.IsType<LuckyBalloonItems>(new PvfLuckyBalloonItemContentSource(index).Load());
        Assert.Equal(490002057, balloons.BoxId);
        Assert.Equal([490002058, 490002059, 490002060, 490002061], balloons.Darts.ToArray());
        Assert.Equal(count, await index.WarmAsync(default));
    }
}
