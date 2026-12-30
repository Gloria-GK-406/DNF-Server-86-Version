using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Events;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Testing;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed partial class PvfActivityStackableTests
{
    [Fact]
    public async Task Bingo_buttons_inventory_and_draw_ranges_follow_the_five_marked_operands()
    {
        using var file = new BuiltArchive(BingoBuilder());
        var index = new PvfActivityStackableIndex(file.Provider);
        Assert.True(await index.WarmAsync(default) > 0);
        var source = new PvfBingoNativeDefinitionSource(file.Provider, index);
        var actions = new PvfStackableActionDefinitionSource(file.Provider);
        var rules = new BingoNativeRuleService(source, actions, TestRequired.Absent<IItemPlacementRuleService>());
        int[] byButton = [431, 540, 152, 371, 220];
        Assert.Equal(byButton, rules.BoxItemIds);
        var current = rules.ForDay(null, new DateOnly(2030, 1, 1));
        var round = new BingoNativeRoundRules(new(new Dictionary<byte, byte[]> { [1] = current.Marks },
            new Dictionary<byte, byte>(), []), rules.BoxItemIds);
        for (var band = 0; band < byButton.Length; band++)
        {
            var id = byButton[band];
            Assert.Equal(id, rules.BoxItemFor((uint)band));
            Assert.True(rules.IsBox(id));
            Assert.True((await actions.GetAsync(id, default))!.IsReadable);
            Assert.Equal(band * 10 + 1, round.OpenBox(current, id, (first, _) => first)!.Value.Drawn);
            Assert.Equal(band * 10 + 10, round.OpenBox(current, id, (_, past) => past - 1)!.Value.Drawn);
        }
        Assert.Null(rules.BoxItemFor(5));
        Assert.False(rules.IsBox(10000104));
        Assert.Null(round.OpenBox(current, 10000104, (_, _) => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("overlap")]
    [InlineData("non-band")]
    [InlineData("other-series")]
    [InlineData("extra-operand")]
    [InlineData("duplicate")]
    [InlineData("wrong-type")]
    [InlineData("cost")]
    public void Bingo_never_replaces_a_missing_or_invalid_band_with_an_unmarked_box(string defect)
    {
        using var file = new BuiltArchive(BingoBuilder(defect));
        Assert.Empty(new PvfBingoNativeDefinitionSource(file.Provider, new(file.Provider)).BoxItemIds);
    }

    [Fact]
    public async Task Balloon_box_dart_rolls_and_carried_stacks_all_use_declared_color_order()
    {
        using var file = new BuiltArchive(BalloonBuilder());
        var source = new PvfLuckyBalloonItemContentSource(new(file.Provider));
        var rules = new LuckyBalloonRuleService(TestRequired.Absent<IDungeonDefinitionSource>(),
            TestRequired.Absent<IDailyResetRuleService>(), TestRequired.Absent<ITownDefinitionSource>(), source);
        int[] colors = [882, 634, 220, 740];
        Assert.Equal(colors, rules.DartItemIds);
        Assert.True(rules.OwnsBox(192));
        Assert.False(rules.OwnsBox(490002057));
        var definition = (await new PvfStackableActionDefinitionSource(file.Provider).GetAsync(192, default))!;
        Assert.True(definition.IsReadable);
        Assert.Equal([-1, 1], definition.ActionOperands);
        Assert.True((await new PvfItemUseRuleDefinitionSource(file.Provider).GetAsync(192, default))!.IsReadable);
        Assert.Equal(colors.Order(), Enumerable.Range(0, 200).Select(seed => rules.DrawDart(seed).ItemId).Distinct().Order());
        var at = DateTimeOffset.UnixEpoch;
        var carried = rules.GroupCarriedDarts([Dart(220, 3), Dart(740, 4), Dart(634, 2), Dart(882, 1),
            Dart(490002058, 200), Dart(740, 20, BusinessInventorySpace.Consumable)], at);
        Assert.Equal([1, 2, 3, 4], carried.Select(items => Assert.Single(items).Count));

        static ItemReference Dart(int itemId, int count, BusinessInventorySpace space = BusinessInventorySpace.Material) =>
            new(new object(), new("bag"), count, 1, new ItemSnapshot { ItemId = itemId, Count = count, IsPile = true },
                new BusinessSlot(space, count));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("dupe-color")]
    [InlineData("missing-color")]
    [InlineData("active-color")]
    [InlineData("wrong-operand")]
    [InlineData("wrong-type")]
    [InlineData("equipment")]
    [InlineData("ambiguous")]
    [InlineData("conflict")]
    [InlineData("duplicate-action")]
    [InlineData("nested")]
    [InlineData("cost")]
    public void Invalid_or_ambiguous_balloon_series_is_inactive(string defect)
    {
        using var file = new BuiltArchive(BalloonBuilder(defect));
        Assert.Null(new PvfLuckyBalloonItemContentSource(new(file.Provider)).Load());
    }

    [Theory]
    [InlineData("[appendage group]")]
    [InlineData("[active status recovery]")]
    [InlineData("[except status recovery]")]
    [InlineData("[my status]")]
    [InlineData("[element attack posion]")]
    [InlineData("[change ultimate skill cutscene]")]
    [InlineData("[passive object in stackable]")]
    [InlineData("[buff]")]
    [InlineData("[hp recovery]")]
    [InlineData("[consume item]")]
    public async Task Event_box_cannot_also_trigger_a_second_use(string tag)
    {
        using var file = new BuiltArchive(BingoBuilder(extra: tag));
        var use = new PvfItemUseRuleDefinitionSource(file.Provider);
        var actions = new PvfStackableActionDefinitionSource(file.Provider);
        Assert.Empty(new PvfBingoNativeDefinitionSource(file.Provider, new(file.Provider)).BoxItemIds);
        Assert.False((await actions.GetAsync(220, default))?.IsReadable);
        Assert.False((await use.GetAsync(220, default))?.IsReadable);
    }

    private static PvfArchiveBuilder BingoBuilder(string? defect = null, string? extra = null)
    {
        var b = new PvfArchiveBuilder();
        var list = b.AddScript("stackable", "stackable.lst");
        foreach (var (id, maximum) in new[] { (220, 50), (540, 20), (371, 40), (431, 10), (152, 30), (10000104, 50) })
        {
            var path = $"box-{id}.stk";
            list.Int(id).Quoted(path);
            var changed = id == 220;
            var box = b.AddScript("stackable", path).Tag("[stackable type]")
                .Quoted(changed && defect == "wrong-type" ? "[waste]" : "[etc]").Int(0)
                .Tag("[action type]").Quoted("[bingo]")
                .Int(changed ? defect switch { "overlap" => 40, "non-band" => 49, _ => 50 } : maximum);
            if (changed && defect == "extra-operand") box.Int(9);
            if (changed && extra is not null) box.Tag(extra).Int(50).Int(1);
            if (changed && defect == "cost") box.Tag("[consume item]").Int(300).Int(1);
            if (id == 10000104 ? defect == "other-series" : !changed || defect != "missing")
                box.Tag("[server bingo box]").Int(1);
            if (changed && defect == "duplicate") box.Tag("[server bingo box]").Int(1);
            box.End();
        }
        list.End();
        return b;
    }

    private static PvfArchiveBuilder BalloonBuilder(string? defect = null)
    {
        var b = new PvfArchiveBuilder();
        var list = b.AddScript("stackable", "stackable.lst").Int(192).Quoted("balloon.stk")
            .Int(490002057).Quoted("old.stk");
        foreach (var id in new[] { 882, 634, 220, 740 })
        {
            list.Int(id).Quoted($"dart-{id}.stk");
            var dart = b.AddScript("stackable", $"dart-{id}.stk").Tag("[stackable type]").Quoted("[material]").Int(0);
            if (id == 882 && defect == "active-color") dart.Tag("[action type]").Quoted("[other]");
            dart.End();
        }
        list.End();
        var box = Box("balloon.stk", defect == "wrong-type" ? "[etc]" : "[expert town potion]", defect == "wrong-operand" ? 0 : -1);
        if (defect == "cost") box.Tag("[consume item]").Int(300).Int(1);
        if (defect == "duplicate-action") box.Tag("[action type]").Quoted("[lucky balloon item]").Int(-1).Int(1);
        if (defect == "nested") box.Tag("[nested]");
        if (defect != "missing") box.Tag("[server lucky balloon darts]").Int(882).Int(634).Int(220)
            .Int(defect switch { "dupe-color" => 220, "missing-color" => 987, _ => 740 });
        if (defect == "nested") box.Tag("[/nested]");
        if (defect == "conflict") box.Tag("[server bingo box]").Int(1);
        box.End();
        if (defect == "equipment") b.AddScript("equipment", "equipment.lst").Int(740).Quoted("dart.equ").End();
        var historical = Box("old.stk", "[expert town potion]", -1);
        if (defect == "ambiguous") historical.Tag("[server lucky balloon darts]").Int(882).Int(634).Int(220).Int(740);
        historical.End();
        return b;

        PvfArchiveBuilder.ScriptWriter Box(string path, string type, int first) =>
            b.AddScript("stackable", path).Tag("[stackable type]").Quoted(type).Int(0)
                .Tag("[action type]").Quoted("[lucky balloon item]").Int(first).Int(1);
    }
}
