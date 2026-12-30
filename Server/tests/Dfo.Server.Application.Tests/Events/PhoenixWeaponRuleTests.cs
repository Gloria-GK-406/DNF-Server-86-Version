using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Application.Events;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Events;

public sealed class PhoenixWeaponRuleTests
{
    [Theory]
    [InlineData("bare")]
    [InlineData("enabled")]
    [InlineData("usable-in-village")]
    public async Task Moved_boxes_and_nonconsecutive_pairs_follow_the_archive(string variant)
    {
        using var archive = Build(variant);
        var rules = Rules(archive);
        Assert.Null((await rules.CheckWeaponContentAsync(default)).UnavailableReason);
        Assert.True(rules.HandlesStarterBox(825));
        Assert.False(rules.HandlesStarterBox(10005151));
        Assert.Equal(825, rules.StarterBox);
        Assert.Equal(62101, rules.PermanentTemplate(51401));
        Assert.Equal(64101, rules.PermanentTemplate(51309));
        Assert.Null(rules.PermanentTemplate(62101));
        Assert.Null(rules.PermanentTemplate(401000003));

        var progress = new PhoenixWeaponProgress(new(1), new(15), 51401, 0, 0, 0, 0, false, false);
        var now = DateTimeOffset.FromUnixTimeSeconds(10);
        var item = new ItemSnapshot { LegacyKind = 1, ItemId = 51401, ItemUid = new(15), ExpireTime = 30 };
        Assert.True(rules.IsRegistered(item, progress, now));
        Assert.False(rules.IsRegistered(item with { ItemUid = new(16) }, progress, now));
        Assert.False(rules.IsRegistered(item, progress, now.AddSeconds(20)));
        var permanent = item with { ItemId = 62101, ExpireTime = 0 };
        Assert.False(rules.IsRegistered(permanent, progress, now));
        Assert.True(rules.IsRegistered(permanent, progress with { Permanent = true }, now));
        Assert.False(rules.IsRegistered(permanent with { ItemId = 51402 }, progress with { Permanent = true }, now));
        Assert.Equal(973, await rules.ExchangeBoxAsync(progress with { Permanent = true }, permanent with { Attribute = 13 }, 0, 55, default));
        Assert.Null(await rules.ExchangeBoxAsync(progress with { Permanent = true }, permanent with { Attribute = 15 }, 0, 55, default));
        Assert.Null(await rules.ExchangeBoxAsync(progress, item with { Attribute = 13 }, 0, 55, default));
        Assert.Null(await rules.ExchangeBoxAsync(progress with { Permanent = true, Exchanged = true }, permanent with { Attribute = 13 }, 0, 55, default));
    }

    [Theory]
    [InlineData(3, 50, true)]
    [InlineData(3, 60, true)]
    [InlineData(3, 49, false)]
    [InlineData(3, 61, false)]
    [InlineData(0, 55, false)]
    public async Task Requiem_selection_must_be_usable_by_the_owner_before_surrendering_the_weapon(
        byte job, byte level, bool eligible)
    {
        using var archive = Build("exchange-recipient");
        var rules = Rules(archive);
        Assert.Null((await rules.CheckWeaponContentAsync(default)).UnavailableReason);
        var saved = new PhoenixWeaponProgress(new(1), new(15), 51401, 0, 0, 0, 0, true, false);
        var held = new ItemSnapshot { LegacyKind = 1, ItemId = 62101, ItemUid = new(15), Attribute = 13 };
        Assert.Equal(eligible ? 973 : (int?)null, await rules.ExchangeBoxAsync(saved, held, job, level, default));
    }

    [Theory]
    [InlineData("missing-marker")]
    [InlineData("disabled")]
    [InlineData("wrong-type")]
    [InlineData("wrong-marker-arity")]
    [InlineData("duplicate-marker")]
    [InlineData("nested-marker")]
    [InlineData("missing-event")]
    [InlineData("missing-exchange")]
    [InlineData("missing-level")]
    [InlineData("invalid-level")]
    [InlineData("duplicate-level")]
    [InlineData("duplicate-exchange")]
    [InlineData("overlap-boxes")]
    [InlineData("missing-list")]
    [InlineData("duplicate-list")]
    [InlineData("odd-list")]
    [InlineData("negative")]
    [InlineData("non-numeric")]
    [InlineData("duplicate-source")]
    [InlineData("duplicate-target")]
    [InlineData("overlap-templates")]
    [InlineData("missing-target")]
    [InlineData("wrong-slot")]
    [InlineData("another-season")]
    [InlineData("wrong-upgrade")]
    [InlineData("missing-reward-weapon")]
    [InlineData("reward-without-script")]
    [InlineData("reward-not-equipment")]
    [InlineData("reward-wrong-slot")]
    [InlineData("reward-count")]
    [InlineData("reward-limited")]
    [InlineData("reward-expiring")]
    [InlineData("reward-invalid-period")]
    [InlineData("reward-invalid-durability")]
    [InlineData("reward-other-activity")]
    [InlineData("reward-purchase-only")]
    [InlineData("reward-repeat-invalid-count")]
    [InlineData("growth-reserves-exchange")]
    [InlineData("growth-reserves-starter")]
    [InlineData("starter-invalid-level")]
    [InlineData("exchange-invalid-level")]
    [InlineData("exchange-unreachable-level")]
    [InlineData("exchange-invalid-job")]
    [InlineData("exchange-tournament-only")]
    [InlineData("exchange-has-action")]
    [InlineData("exchange-consumes-material")]
    [InlineData("exchange-has-effect")]
    [InlineData("exchange-invalid-daily-limit")]
    public async Task Inconsistent_or_incomplete_archives_do_not_activate(string variant)
    {
        using var archive = Build(variant);
        var rules = Rules(archive);
        Assert.NotNull((await rules.CheckWeaponContentAsync(default)).UnavailableReason);
        if (variant is "missing-event" or "odd-list" or "overlap-boxes" or "missing-target")
            Assert.True(rules.HandlesStarterBox(825));
    }

    [Theory]
    [InlineData("growth-orphan")]
    [InlineData("growth-mismatch")]
    [InlineData("two-phoenix-boxes")]
    [InlineData("two-events")]
    public async Task Orphaned_or_ambiguous_event_boxes_never_fall_back_to_an_ordinary_opening(string variant)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(1001).Quoted("box.stk").Int(1002).Quoted("other.stk").End();
        if (variant is "growth-mismatch" or "two-events")
            builder.AddScript("event/chn_event", "chn_growthequipmentevent.evt").Tag("[growth equipment box index]")
                .Int(variant == "two-events" ? 1001 : 1002).End();
        var box = builder.AddScript("stackable", "box.stk").Tag("[stackable type]").Quoted("[booster selection]").Int(0);
        if (variant is "two-phoenix-boxes" or "two-events") box.Tag("[server phoenix starter box]");
        else box.Tag("[server growth equipment rewards]").Int(703).Int(711);
        box.End();
        builder.AddScript("stackable", "other.stk").Tag("[stackable type]").Quoted("[booster selection]").Int(0)
            .Tag("[server phoenix starter box]").Int(1).End();
        using var archive = new ActivityEquipmentArchive(builder);
        var growth = new PvfGrowthEquipmentDefinitionSource(archive.Provider, archive.Stackables);
        var phoenix = new PvfPhoenixWeaponDefinitionSource(archive.Provider, archive.Stackables);
        if (variant == "two-phoenix-boxes")
            Assert.Equal([1001, 1002], phoenix.ReadEquipment()!.StarterBoxes.Order());
        if (variant == "growth-mismatch")
            Assert.Equal([1001, 1002], growth.Read()!.ReservedBoxes.Order());
        using var opening = new OpeningFixture(services =>
        {
            services.AddSingleton<IGrowthEquipmentDefinitionSource>(growth);
            services.AddSingleton<IPhoenixWeaponDefinitionSource>(phoenix);
        });
        await opening.Host.Seed(80, 1001, 1);
        var refusal = await Assert.ThrowsAsync<OpeningRejectedException>(() => opening.Package());
        Assert.Equal(OpeningRejection.UnsupportedContent, refusal.Reason);
        if (variant == "two-events") Assert.Contains("Multiple events", refusal.Message);
        Assert.Equal(1, opening.Host.Count(1001));
        Assert.Equal(0, opening.Host.Count(3));
    }

    private static PhoenixWeaponRuleService Rules(ActivityEquipmentArchive archive) =>
        new(new PvfPhoenixWeaponDefinitionSource(archive.Provider, archive.Stackables),
            archive.Items, archive.Packages, TestRequired.Absent<IDungeonDefinitionSource>(),
            new PvfGrowthEquipmentDefinitionSource(archive.Provider, archive.Stackables), archive.ItemUse);

    private static ActivityEquipmentArchive Build(string variant)
    {
        var builder = new PvfArchiveBuilder();
        if (variant is "growth-reserves-exchange" or "growth-reserves-starter")
            builder.AddScript("event/chn_event", "chn_growthequipmentevent.evt").Tag("[growth equipment box index]")
                .Int(variant == "growth-reserves-exchange" ? 973 : 825).End();
        if (variant != "missing-event")
        {
            var activity = builder.AddScript("event/chn_event", "chn_phoenixweapon.evt");
            if (variant != "missing-exchange")
                activity.Tag("[change weapon item index]").Int(variant == "overlap-boxes" ? 825 : 973);
            if (variant == "duplicate-exchange") activity.Tag("[change weapon item index]").Int(973);
            if (variant != "missing-level") activity.Tag("[change phoenix weapon by upgrade value]").Int(variant == "invalid-level" ? 32 : 13);
            if (variant == "duplicate-level") activity.Tag("[change phoenix weapon by upgrade value]").Int(13);
            if (variant != "missing-list")
            {
                activity.Tag("[phoenix weapon list]").Int(51401).Int(62101).Int(variant == "duplicate-source" ? 51401 : 51309);
                if (variant == "non-numeric") activity.Quoted("64101");
                else if (variant != "odd-list")
                    activity.Int(variant switch { "duplicate-target" => 62101, "overlap-templates" => 51401, "negative" => -1, _ => 64101 });
                activity.Tag("[/phoenix weapon list]");
            }
            if (variant == "duplicate-list")
                activity.Tag("[phoenix weapon list]").Int(51401).Int(62101).Tag("[/phoenix weapon list]");
            activity.End();
        }
        builder.AddScript("stackable", "stackable.lst").Int(825).Quoted("starter.stk").Int(973).Quoted("exchange.stk")
            .Int(910).Quoted("material.stk").End();
        builder.AddScript("stackable", "material.stk").Tag("[stackable type]").Quoted("[material]").Int(0).End();
        var box = builder.AddScript("stackable", "starter.stk")
            .Tag("[stackable type]").Quoted(variant == "wrong-type" ? "[etc]" : "[booster selection]").Int(0)
            .Tag("[booster category num]").Int(1).Int(1).Tag("[booster selection num]").Int(1)
            .Tag("[booster select category]").Int(0).Int(0).Tag("[equipment]").Int(51401).Int(1)
            .Int(variant == "another-season" ? 51517 : 51309).Int(1).Tag("[/equipment]");
        if (variant == "nested-marker") box.Tag("[server phoenix starter box]");
        box.Tag("[/booster select category]");
        if (variant == "starter-invalid-level") box.Tag("[minimum level]").Int(50).Tag("[maximum level]").Int(20);
        if (variant is not ("missing-marker" or "nested-marker"))
        {
            box.Tag("[server phoenix starter box]");
            if (variant != "bare") box.Int(variant == "disabled" ? 0 : 1);
            if (variant == "wrong-marker-arity") box.Int(1);
            if (variant == "duplicate-marker") box.Tag("[server phoenix starter box]");
        }
        box.End();
        var exchange = builder.AddScript("stackable", "exchange.stk").Tag("[stackable type]").Quoted("[booster selection]").Int(0)
            .Tag("[booster category num]").Int(1).Int(variant == "reward-repeat-invalid-count" ? 2 : 1)
            .Tag("[booster selection num]").Int(1)
            .Tag("[booster select category]").Int(0).Int(0).Tag("[booster equipment upgrade]").Int(variant == "wrong-upgrade" ? 10 : 12)
            .Tag("[equipment]").Int(62555).Int(1).Int(variant == "reward-not-equipment" ? 910 : 62556)
            .Int(variant == "reward-count" ? 2 : 1).Tag("[/equipment]").Tag("[/booster select category]");
        if (variant == "reward-other-activity") exchange.Tag("[server growth equipment rewards]").Int(951).Int(952);
        if (variant == "exchange-invalid-level") exchange.Tag("[minimum level]").Int(50).Tag("[maximum level]").Int(20);
        if (variant == "exchange-unreachable-level") exchange.Tag("[minimum level]").Int(500);
        if (variant == "exchange-recipient")
            exchange.Tag("[usable job]").Quoted("[mage]").Tag("[/usable job]")
                .Tag("[minimum level]").Int(50).Tag("[maximum level]").Int(60);
        if (variant == "exchange-invalid-job") exchange.Tag("[usable job]").Quoted("[missing]").Tag("[/usable job]");
        if (variant == "exchange-invalid-daily-limit") exchange.Tag("[total usable count]").Int(0);
        if (variant == "exchange-tournament-only") exchange.Tag("[action usable place]").Quoted("[tournament]");
        if (variant == "usable-in-village") exchange.Tag("[action usable place]").Quoted("[village]");
        if (variant == "exchange-has-action") exchange.Tag("[action type]").Quoted("[repair equipment]");
        if (variant == "exchange-consumes-material") exchange.Tag("[consume item]").Int(910).Int(1);
        if (variant == "exchange-has-effect") exchange.Tag("[hp recovery]").Int(1);
        if (variant == "reward-purchase-only") exchange.Tag("[package data selection]").Int(1);
        if (variant == "reward-repeat-invalid-count")
            exchange.Tag("[booster select category]").Int(1).Int(0).Tag("[booster equipment upgrade]").Int(12)
                .Tag("[equipment]").Int(62555).Int(2).Tag("[/equipment]").Tag("[/booster select category]");
        exchange.End();
        var equipment = builder.AddScript("equipment", "equipment.lst");
        foreach (var id in new[] { 51401, 62101, 51309, 64101, 62555, 62556 })
        {
            if (id == 64101 && variant == "missing-target" || id == 62556 && variant == "missing-reward-weapon") continue;
            equipment.Int(id).Quoted($"{id}.equ");
            if (id == 62556 && variant == "reward-without-script") continue;
            var wrongSlot = id == 64101 && variant == "wrong-slot" || id == 62556 && variant == "reward-wrong-slot";
            var template = builder.AddScript("equipment", $"{id}.equ").Tag("[equipment type]")
                .Quoted(wrongSlot ? "[coat]" : "[weapon]").Int(0);
            if (id == 62556)
            {
                if (variant == "reward-limited") template.Tag("[usable period]").Int(7);
                if (variant == "reward-expiring") template.Tag("[expiration date]").Quoted("2037-02-01 06:00:00");
                if (variant == "reward-invalid-period") template.Tag("[usable period]").Quoted("seven");
                if (variant == "reward-invalid-durability") template.Tag("[durability]").Int(-1);
            }
            template.End();
        }
        equipment.End();
        return new(builder);
    }
}
