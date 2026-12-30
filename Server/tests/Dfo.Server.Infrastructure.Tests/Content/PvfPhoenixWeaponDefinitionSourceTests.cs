using Dfo.Pvf.Tests.Support;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfPhoenixWeaponDefinitionSourceTests
{
    [Theory]
    [InlineData("moved")]
    [InlineData("missing-index")]
    [InlineData("duplicate-index")]
    [InlineData("reused-item")]
    [InlineData("wrong-type")]
    [InlineData("wrong-action")]
    [InlineData("nested-action")]
    [InlineData("duplicate-action")]
    [InlineData("wrong-argument")]
    [InlineData("trailing-argument")]
    [InlineData("other-effect")]
    [InlineData("equipment-collision")]
    public void Only_the_evt_voucher_with_its_matching_action_can_be_consumed(string variant)
    {
        var builder = new PvfArchiveBuilder();
        var activity = builder.AddScript("event/chn_event", "chn_phoenixweapon.evt");
        if (variant != "missing-index") activity.Tag("[change period item index]").Int(817);
        if (variant == "duplicate-index") activity.Tag("[change period item index]").Int(817);
        activity.End();
        builder.AddScript("stackable", "stackable.lst").Int(817).Quoted("voucher.stk")
            .Int(10005170).Quoted("previous.stk").End();
        builder.AddScript("stackable", "previous.stk").Tag("[stackable type]").Quoted("[etc]").Int(0)
            .Tag("[action type]").Quoted("[change phoenix period]").Int(0).Int(0).Tag("[/action type]").End();
        var voucher = builder.AddScript("stackable", "voucher.stk")
            .Tag("[stackable type]").Quoted(variant == "wrong-type" ? "[material]" : "[etc]").Int(0);
        if (variant == "nested-action") voucher.Tag("[group]");
        if (variant != "reused-item")
        {
            voucher.Tag("[action type]").Quoted(variant == "wrong-action" ? "[change growth equipment]" : "[change phoenix period]")
                .Int(0).Int(variant == "wrong-argument" ? 1 : 0);
            if (variant == "trailing-argument") voucher.Int(0);
            voucher.Tag("[/action type]");
        }
        if (variant == "nested-action") voucher.Tag("[/group]");
        if (variant == "duplicate-action") voucher.Tag("[action type]").Quoted("[change phoenix period]").Int(0).Int(0).Tag("[/action type]");
        if (variant == "other-effect") voucher.Tag("[server skill reset]");
        voucher.End();
        if (variant == "equipment-collision") builder.AddScript("equipment", "equipment.lst").Int(817).Quoted("sword.equ").End();
        using var archive = new EquipmentContentArchive(builder);
        var definition = new PvfPhoenixWeaponDefinitionSource(archive.Provider, new(archive.Provider));

        Assert.Equal(variant == "moved" ? 817 : (int?)null, definition.ReadPermanentVoucher());
    }
}
