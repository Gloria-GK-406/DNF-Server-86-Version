using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfPhantomAnvilContentSourceTests
{
    [Theory]
    [InlineData("moved")]
    [InlineData("missing")]
    [InlineData("repeat")]
    [InlineData("negative")]
    [InlineData("type")]
    [InlineData("tail")]
    [InlineData("wrong-hammer")]
    public void Daily_mail_reads_one_evt_row_while_upgrade_refunds_remain_bound_to_the_A21_hammer(string variant)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("npc", "npc.lst").Int(367).Quoted("anvil.npc").End();
        builder.AddScript("etc", "illusion_upgrade_rental.etc").Tag("[group]").Quoted("[swordman]").Int(0)
            .Tag("[package selection]").Int(800).Int(0).Int(0).Int(1).Tag("[/package selection]").Tag("[/group]").End();
        var upgrades = builder.AddScript("etc", "upgrade.etc").Tag("[table type]").Quoted("illusion_upgrade_event");
        var rewards = builder.AddScript("event", "illusionupgradeevent.evt").Tag("[reward]");
        for (var level = 1; level <= 20; level++)
        {
            for (var column = 0; column < 19; column++) upgrades.Int(column == 11 ? 3 : 0);
            rewards.Int(level).Int(901).Int(1);
        }
        upgrades.End();
        rewards.Tag("[/reward]").Tag("[fail reward]");
        for (var level = 1; level <= 20; level++)
            rewards.Int(level).Int(variant == "wrong-hammer" ? 100 : 490000660).Int(1);
        rewards.Tag("[/fail reward]");
        if (variant != "missing")
        {
            rewards.Tag("[daily reward]").Int(807);
            if (variant == "type") rewards.Quoted("4");
            else rewards.Int(variant == "negative" ? -1 : 4);
            if (variant == "tail") rewards.Int(1);
            rewards.Tag("[/daily reward]");
            if (variant == "repeat") rewards.Tag("[daily reward]").Int(808).Int(2).Tag("[/daily reward]");
        }
        rewards.End();
        using var archive = new EquipmentContentArchive(builder);
        var reader = new PvfPhantomAnvilContentSource(archive.Provider);

        if (variant == "wrong-hammer")
        {
            Assert.Throws<InvalidDataException>(() => reader.Load());
            return;
        }
        var catalog = reader.Load();
        Assert.Equal(20, catalog.Tiers.Count);
        Assert.Equal(variant == "moved" ? new ItemDeliveryGrant(807, 4) : null, catalog.DailyReward);
    }
}
