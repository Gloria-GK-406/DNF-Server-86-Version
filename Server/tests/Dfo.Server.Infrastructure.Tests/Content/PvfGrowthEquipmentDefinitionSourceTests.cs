using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfGrowthEquipmentDefinitionSourceTests
{
    [Theory]
    [InlineData("changed")]
    [InlineData("missing")]
    [InlineData("nested")]
    [InlineData("wrong-box")]
    [InlineData("action")]
    [InlineData("duplicate")]
    [InlineData("same-coupon")]
    [InlineData("box-collision")]
    [InlineData("wrong-kind")]
    [InlineData("non-positive")]
    [InlineData("missing-first")]
    [InlineData("truncated")]
    [InlineData("conflicting-effect")]
    [InlineData("trailing")]
    public void Event_reserves_its_box_and_only_a_complete_root_binding_selects_the_two_coupons(string variant)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("event/chn_event", "chn_growthequipmentevent.evt")
            .Tag("[growth equipment box index]").Int(701)
            .Tag("[upgrade item info]").Int(901).Int(5)
            .Tag("[unlimited item info]").Int(902).Int(200).End();
        builder.AddScript("stackable", "stackable.lst").Int(701).Quoted("selection.stk").End();
        var script = builder.AddScript("stackable", "selection.stk")
            .Tag("[stackable type]").Quoted(variant == "wrong-box" ? "[etc]" : "[booster selection]").Int(0);
        if (variant == "action") script.Tag("[action type]").Quoted("[add fatigue]").Int(1).Tag("[/action type]");
        if (variant == "nested") script.Tag("[booster select category]").Int(0).Int(0);
        if (variant != "missing")
        {
            script.Tag("[server growth equipment rewards]").Int(variant == "missing-first" ? 0 : 703);
            if (variant == "wrong-kind") script.Quoted("711");
            else if (variant != "truncated")
                script.Int(variant switch { "non-positive" => -1, "box-collision" => 701, "same-coupon" => 703, _ => 711 });
            if (variant == "trailing") script.Int(752);
            if (variant == "duplicate") script.Tag("[server growth equipment rewards]").Int(703).Int(711);
            if (variant == "conflicting-effect") script.Tag("[server phoenix starter box]").Int(1);
        }
        if (variant == "nested") script.Tag("[/booster select category]");
        script.End();
        using var archive = new EquipmentContentArchive(builder);

        var definition = new PvfGrowthEquipmentDefinitionSource(archive.Provider, new(archive.Provider)).Read();

        Assert.NotNull(definition);
        Assert.Equal(701, definition.WeaponBox);
        Assert.Equal(variant == "changed" ? new GrowthEquipmentCoupons(703, 711) : null, definition.Coupons);
        int[] reserved = variant switch
        {
            "missing" or "nested" => [],
            "missing-first" => [711],
            "non-positive" or "wrong-kind" or "box-collision" or "same-coupon" or "truncated" => [703],
            _ => [703, 711],
        };
        Assert.Equal(reserved, definition.ReservedCoupons.Order());
    }

    [Fact]
    public void Invalid_box_reserves_both_declared_positions_without_changing_the_valid_season()
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("event/chn_event", "chn_growthequipmentevent.evt").Tag("[growth equipment box index]").Int(701).End();
        builder.AddScript("stackable", "stackable.lst").Int(701).Quoted("valid.stk").Int(702).Quoted("broken.stk").End();
        builder.AddScript("stackable", "valid.stk").Tag("[stackable type]").Quoted("[booster selection]").Int(0)
            .Tag("[server growth equipment rewards]").Int(703).Int(711).End();
        builder.AddScript("stackable", "broken.stk").Tag("[stackable type]").Quoted("[booster selection]").Int(0)
            .Tag("[server growth equipment rewards]").Int(705).Int(0)
            .Tag("[server growth equipment rewards]").Int(703).Int(713).Int(999)
            .Tag("[server phoenix starter box]").Int(1).End();
        using var archive = new EquipmentContentArchive(builder);

        var definition = new PvfGrowthEquipmentDefinitionSource(archive.Provider, new(archive.Provider)).Read();

        Assert.NotNull(definition);
        Assert.Equal(new GrowthEquipmentCoupons(703, 711), definition.Coupons);
        Assert.Equal([701, 702], definition.ReservedBoxes.Order());
        Assert.Equal([703, 705, 711, 713], definition.ReservedCoupons.Order());
    }

    [Theory]
    [InlineData("override")]
    [InlineData("disabled")]
    [InlineData("malformed")]
    public void Stock_path_uses_explicit_declarations_without_restoring_stale_coupons(string variant)
    {
        const string directory = "event/chn_event_20131126_growth_weapon";
        const string name = "chn_growthweapon_box_10002510.stk";
        var builder = new PvfArchiveBuilder();
        builder.AddScript("event/chn_event", "chn_growthequipmentevent.evt").Tag("[growth equipment box index]").Int(701).End();
        builder.AddScript("stackable", "stackable.lst").Int(701).Quoted(directory + "/" + name).End();
        var script = builder.AddScript("stackable/" + directory, name)
            .Tag("[stackable type]").Quoted("[booster selection]").Int(0);
        if (variant == "disabled") script.Tag("[server no defaults]");
        else script.Tag("[server growth equipment rewards]").Int(703).Int(variant == "override" ? 711 : 0);
        script.End();
        using var archive = new EquipmentContentArchive(builder);

        var definition = new PvfGrowthEquipmentDefinitionSource(archive.Provider, new(archive.Provider)).Read();

        Assert.NotNull(definition);
        Assert.Equal(variant == "override" ? new GrowthEquipmentCoupons(703, 711) : null, definition.Coupons);
        Assert.Equal(variant != "disabled", definition.ReservedCoupons.Contains(703));
        Assert.DoesNotContain(10002508, definition.ReservedCoupons);
        Assert.DoesNotContain(10002509, definition.ReservedCoupons);
    }
}
