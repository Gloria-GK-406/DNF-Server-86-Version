using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfEquipmentReinforcementDefinitionSourceTests
{
    [Theory]
    [InlineData("moved")]
    [InlineData("wrong-role")]
    [InlineData("not-listed")]
    [InlineData("extra-reward")]
    [InlineData("duplicate-reward")]
    [InlineData("duplicate-tool")]
    [InlineData("wrong-type")]
    [InlineData("nested-action")]
    [InlineData("conflicting-effect")]
    [InlineData("missing-reward")]
    [InlineData("missing-event")]
    [InlineData("wrong-action")]
    [InlineData("broken-range")]
    [InlineData("partial-pair")]
    public async Task Phoenix_ownership_requires_the_event_reward_and_the_tools_own_shape(string variant)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst")
            .Int(9200).Quoted("tool.stk").Int(10005169).Quoted("retired.stk").Int(9300).Quoted("fixed.stk").End();
        builder.AddScript("stackable", "fixed.stk").Tag("[equipment reinforcement ticket]")
            .Int(7).Int(100).Quoted("fixed").Int(-1).End();
        foreach (var script in new[] { "tool.stk", "retired.stk" })
        {
            var item = builder.AddScript("stackable", script).Tag("[stackable type]")
                .Quoted(variant == "wrong-type" ? "[etc]" : "[town and dungeon]").Int(0);
            if (variant == "nested-action") item.Tag("[nested]");
            item.Tag("[action type]")
                .Quoted(variant == "wrong-action" ? "[portable amplify]" : "[portable upgrade]")
                .Int(3).Int(variant == "broken-range" ? 2 : 7).Tag("[/action type]")
                .Tag("[check usable itemlevel]").Int(9).Int(69);
            if (variant == "nested-action") item.Tag("[/nested]");
            if (variant == "conflicting-effect") item.Tag("[server skill points]").Int(1).Int(0);
            item.End();
        }
        if (variant != "missing-event")
        {
            var activity = builder.AddScript("event/chn_event", "chn_phoenixweapon.evt");
            if (variant != "missing-reward") activity.Tag("[reward item index]").Int(9100).Int(9200);
            if (variant == "duplicate-reward") activity.Tag("[reward item index]").Int(9100).Int(9200);
            if (variant == "extra-reward") activity.Int(9300);
            activity.Tag("[change period item index]").Int(variant == "wrong-role" ? 9200 : 9100)
                .Tag("[phoenix weapon upgrade item]").Int(9300);
            if (variant != "not-listed") activity.Int(9200);
            if (variant == "duplicate-tool") activity.Int(9200);
            activity.Tag("[/phoenix weapon upgrade item]").Tag("[phoenix weapon list]").Int(5001);
            if (variant != "partial-pair") activity.Int(6049);
            activity.Tag("[/phoenix weapon list]").End();
        }
        using var archive = new EquipmentContentArchive(builder);
        var source = new PvfEquipmentReinforcementDefinitionSource(archive.Provider, [new PvfPhoenixWeaponUpgradeTicketReader()]);

        Assert.Null(await source.GetTicketAsync(10005169, default));
        Assert.Equal("fixed", (await source.GetTicketAsync(9300, default))?.ApplyMode);
        var result = await source.GetTicketAsync(9200, default);
        if (variant == "moved")
        {
            Assert.NotNull(result);
            Assert.Equal(((int, int)?)(3, 7), result.AllowedCurrentUpgradeLevels);
            Assert.Equal(((int, int)?)(9, 69), result.AllowedEquipmentLevels);
            Assert.Equal([4, 5, 6, 7, 8], result.RandomLevels.Select(row => (int)row.Level));
            Assert.NotNull(result.AllowedTargetItemIds);
            Assert.True(result.AllowedTargetItemIds.SetEquals([5001, 6049]));
        }
        else Assert.Null(result);
        if (variant == "missing-event") Assert.NotNull(await source.GetPortableToolAsync(9200, default));
        else Assert.Null(await source.GetPortableToolAsync(9200, default));
        if (variant == "moved") Assert.NotNull(await source.GetPortableToolAsync(10005169, default));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("wrong-kind")]
    [InlineData("negative")]
    [InlineData("empty")]
    [InlineData("duplicate-section")]
    public async Task Fixed_ticket_target_restrictions_are_positive_sets_and_never_fall_back_to_unrestricted(string variant)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(9100).Quoted("ticket.stk").End();
        var script = builder.AddScript("stackable", "ticket.stk").Tag("[equipment reinforcement ticket]")
            .Int(11).Int(100).Quoted("fixed").Int(-1).Tag("[stackable action limit index]");
        if (variant != "empty") script.Int(1234).Int(variant == "negative" ? -1 : 4950).Int(1234);
        if (variant == "wrong-kind") script.Quoted("1234");
        script.Tag("[/stackable action limit index]");
        if (variant == "duplicate-section") script.Tag("[stackable action limit index]").Int(6225).Tag("[/stackable action limit index]");
        script.End();
        using var archive = new EquipmentContentArchive(builder);
        var source = new PvfEquipmentReinforcementDefinitionSource(archive.Provider);

        if (variant == "changed")
        {
            var ticket = await source.GetTicketAsync(9100, default);
            Assert.NotNull(ticket?.AllowedTargetItemIds);
            Assert.True(ticket.AllowedTargetItemIds.SetEquals([1234, 4950]));
        }
        else await Assert.ThrowsAsync<InvalidDataException>(() => source.GetTicketAsync(9100, default).AsTask());
    }

    [SkippableFact]
    public async Task Stock_fixed_event_tickets_preserve_their_distinct_equipment_lists()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentReinforcementDefinitionSource(provider, [new PvfPhoenixWeaponUpgradeTicketReader()]);
        foreach (var (id, count) in new[]
        {
            (10002508, 28), (10003175, 28), (10003176, 28), (490002175, 32), (490002176, 32), (10005282, 60),
            (490003057, 62), (10005160, 58), (10005161, 58), (10005162, 58), (10005163, 58), (10005164, 58), (10005165, 58),
        })
        {
            var ticket = await source.GetTicketAsync(id, default);
            Assert.NotNull(ticket?.AllowedTargetItemIds);
            Assert.Equal(count, ticket.AllowedTargetItemIds.Count);
        }
    }

    [SkippableFact]
    public async Task Phoenix_tool_reads_the_activity_weapon_list_and_replacement_range()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentReinforcementDefinitionSource(provider, [new PvfPhoenixWeaponUpgradeTicketReader()]);

        var ticket = await source.GetTicketAsync(10005169, default);
        Assert.NotNull(ticket);
        Assert.Equal("random", ticket.ApplyMode);
        Assert.Equal(((int, int)?)(0, 14), ticket.AllowedCurrentUpgradeLevels);
        Assert.Equal(((int, int)?)(1, 85), ticket.AllowedEquipmentLevels);
        Assert.Equal(Enumerable.Range(1, 15).Select(level => new EquipmentUpgradeTicketLevel((byte)level, 1)),
            ticket.RandomLevels);
        Assert.NotNull(ticket.AllowedTargetItemIds);
        Assert.Contains(401030003, ticket.AllowedTargetItemIds);
        Assert.Contains(401030004, ticket.AllowedTargetItemIds);
        Assert.DoesNotContain(101010339, ticket.AllowedTargetItemIds);
    }

    [SkippableTheory]
    [InlineData(10002488, EquipmentUpgradeKind.Reinforcement, 0, 20, 1, 70, 0)]
    [InlineData(10005313, EquipmentUpgradeKind.Amplification, 0, 30, 1, 85, 0)]
    [InlineData(490002393, EquipmentUpgradeKind.Reinforcement, 0, 14, 1, 86, 30000)]
    [InlineData(10007838, EquipmentUpgradeKind.Reinforcement, 0, 14, 1, 85, 30000)]
    public async Task Portable_tools_are_read_from_their_declaration_with_or_without_a_bonus(int itemId,
        EquipmentUpgradeKind kind, int minimumUpgrade, int maximumUpgrade, int minimumLevel, int maximumLevel, int bonus)
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var tool = await new PvfEquipmentReinforcementDefinitionSource(provider).GetPortableToolAsync(itemId, default);
        Assert.Equal(new EquipmentPortableUpgradeTool(itemId, kind, minimumUpgrade, maximumUpgrade, minimumLevel, maximumLevel, bonus), tool);
    }

    [SkippableTheory]
    [InlineData(2682155, 3)]
    [InlineData(2682156, 2)]
    [InlineData(2682157, 1)]
    public async Task Real_blessing_tickets_preserve_weighted_levels_and_restrictions(int itemId, int slot)
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var ticket = await new PvfEquipmentReinforcementDefinitionSource(provider).GetTicketAsync(itemId, default);
        Assert.NotNull(ticket);
        Assert.Equal("random", ticket.ApplyMode);
        Assert.Equal(slot, ticket.SlotRestriction);
        Assert.Equal(2, ticket.SealRestriction);
        Assert.Equal(new[] { 0, 1, 2, 3, 5, 6 }, ticket.AllowedRarities);
        Assert.Equal(new[] { 6, 7, 8, 9, 10, 11, 12, 13 }, ticket.RandomLevels.Select(value => (int)value.Level));
        Assert.Equal(new[] { 15285, 30805, 32150, 11201, 8600, 1440, 437, 82 }, ticket.RandomLevels.Select(value => value.Weight));
    }

    [Theory]
    [InlineData("count")]
    [InlineData("negative")]
    [InlineData("zero")]
    [InlineData("level")]
    [InlineData("duplicate")]
    [InlineData("missing-close")]
    [InlineData("early-close")]
    public async Task Malformed_blessing_ticket_weights_are_rejected_with_source_path(string defect)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(9000).Quoted("ticket.stk").End();
        var script = builder.AddScript("stackable", "ticket.stk")
            .Tag("[enchant random]").Tag("[er_grade]").Int(2)
            .Tag("[er_slot]").Int(1).Tag("[er_seal]").Int(2);
        if (defect == "early-close") script.Tag("[/er_enchant]");
        script.Tag("[er_enchant]").Int(defect == "count" ? 3 : 2)
            .Int(defect == "level" ? 32 : 6).Int(defect == "negative" ? -1 : defect == "zero" ? 0 : 50)
            .Int(defect == "duplicate" ? 6 : 7).Int(defect == "zero" ? 0 : 50);
        if (defect != "early-close") script.Tag("[/er_enchant]");
        if (defect != "missing-close") script.Tag("[/enchant random]");
        script.End();
        using var archive = new EquipmentContentArchive(builder);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new PvfEquipmentReinforcementDefinitionSource(archive.Provider).GetTicketAsync(9000, default).AsTask());
        Assert.Contains("ticket.stk", error.Message);
    }

    [SkippableTheory]
    [InlineData(7275, EquipmentUpgradeKind.Reinforcement, 12, 100)]
    [InlineData(7814, EquipmentUpgradeKind.Reinforcement, 13, 100)]
    [InlineData(10008100, EquipmentUpgradeKind.Amplification, 11, 90)]
    [InlineData(10008107, EquipmentUpgradeKind.Amplification, 12, 90)]
    public async Task Real_fixed_tickets_have_explicit_target_probability_and_mode(int id, EquipmentUpgradeKind kind, byte level, int percent)
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentReinforcementDefinitionSource(provider);
        Assert.Equal(new EquipmentUpgradeTicketDefinition(kind, level, percent, "fixed", -1), await source.GetTicketAsync(id, default));
        Assert.Null(await source.GetTicketAsync(3037, default));
    }

    [Theory]
    [InlineData("type")]
    [InlineData("tail")]
    [InlineData("level")]
    [InlineData("percent")]
    [InlineData("duplicate")]
    [InlineData("both")]
    public async Task Malformed_tickets_throw_with_source_path(string defect)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(9000).Quoted("ticket.stk").End();
        var script = builder.AddScript("stackable", "ticket.stk").Tag("[equipment reinforcement ticket]");
        if (defect == "type") script.Quoted("12"); else script.Int(defect == "level" ? 32 : 12);
        script.Int(defect == "percent" ? 101 : 100).Quoted("fixed").Int(-1);
        if (defect == "tail") script.Int(7);
        if (defect is "duplicate" or "both")
            script.Tag(defect == "both" ? "[equipment amplify reinforcement ticket]" : "[equipment reinforcement ticket]")
                .Int(12).Int(100).Quoted("fixed").Int(-1);
        script.End();
        using var archive = new EquipmentContentArchive(builder);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new PvfEquipmentReinforcementDefinitionSource(archive.Provider).GetTicketAsync(9000, default).AsTask());
        Assert.Contains("ticket.stk", error.Message);
    }

    [Fact]
    public async Task Unknown_well_formed_ticket_mode_is_preserved_for_explicit_rule_rejection()
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(9000).Quoted("ticket.stk").End();
        builder.AddScript("stackable", "ticket.stk").Tag("[equipment reinforcement ticket]")
            .Int(12).Int(0).Quoted("random").Int(5).End();
        using var archive = new EquipmentContentArchive(builder);
        Assert.Equal(new EquipmentUpgradeTicketDefinition(EquipmentUpgradeKind.Reinforcement, 12, 0, "random", 5),
            await new PvfEquipmentReinforcementDefinitionSource(archive.Provider).GetTicketAsync(9000, default));
    }

    [SkippableFact]
    public async Task A21_amplification_has_independent_costs_material_penalties_and_protection_actions()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentReinforcementDefinitionSource(provider);
        var table = Assert.IsType<EquipmentReinforcementTable>(await source.GetAmplificationTableAsync(default));
        Assert.Equal(255, table.Rows.Count);
        Assert.Equal((1, 0, 1, 0, 3242, 1), Row(table, 1));
        Assert.Equal((5, 20000, 2, 1, 3242, 5), Row(table, 5));
        Assert.Equal((8, 30000, 2, 7, 3242, 8), Row(table, 8));
        Assert.Equal((11, 60000, 3, 0, 3242, 11), Row(table, 11));
        Assert.Empty(table.CostWeightByCurrentLevel);
        Assert.Equal(1.5, table.CostWeightsByRarity[2]);
        Assert.Equal(2, table.CostWeightsByEquipmentType[0]);
        Assert.Equal(3244, table.DestroyBonus.ItemId);
        Assert.Equal(new EquipmentReinforcementProtectionDefinition(EquipmentReinforcementProtectionKind.ResetToZero, 0),
            await source.GetProtectionAsync(10004511, default, EquipmentUpgradeKind.Amplification));
        Assert.Equal(new EquipmentReinforcementProtectionDefinition(EquipmentReinforcementProtectionKind.RetainLevel, 7),
            await source.GetProtectionAsync(10007841, default, EquipmentUpgradeKind.Amplification));
        Assert.Null(await source.GetProtectionAsync(7804, default, EquipmentUpgradeKind.Amplification));
        Assert.Null(await source.GetProtectionAsync(10007840, default, EquipmentUpgradeKind.Amplification));
        Assert.Null(await source.GetProtectionAsync(10007841, default)); // Mode is part of the cache key.
    }

    [Fact]
    public async Task Missing_amplification_table_throws_with_archive_path_instead_of_using_normal_rules()
    {
        using var archive = new EquipmentContentArchive(BuildArchive());
        var source = new PvfEquipmentReinforcementDefinitionSource(archive.Provider);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => source.GetAmplificationTableAsync(default).AsTask());
        Assert.Contains("etc/amplifyupgrade.etc", error.Message);
    }

    [SkippableFact]
    public async Task A21_normal_table_equipment_and_protection_actions_are_read_from_the_archive()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentReinforcementDefinitionSource(provider);

        var table = await source.GetNormalTableAsync(default);
        Assert.NotNull(table);
        Assert.Equal(255, table.Rows.Count);
        Assert.Equal(12, table.NoticeLevel);
        Assert.Equal((1, 0, 1, 0, 3037, 10), Row(table, 1));
        Assert.Equal((5, 10000, 2, 1, 3037, 50), Row(table, 5));
        Assert.Equal(20, table.Rows[19].TargetLevel);
        Assert.Equal(3037, table.Rows[19].MaterialItemId);
        Assert.False(table.CostWeightByCurrentLevel.ContainsKey(19));
        Assert.Equal(0.5, table.CostWeightsByRarity[0], 5);
        Assert.Equal(1.2, table.CostWeightsByEquipmentType[0], 5);
        Assert.Equal(120, table.BaseGoldByEquipmentLevel[1]);
        Assert.Equal(0.5, table.CostWeightByCurrentLevel[0], 5);
        Assert.Equal(10, table.DestroyLevelByRarity[0]);
        Assert.Equal(50, table.MaxUpgradeLevelByRarity[1]);
        Assert.False(table.DestroyLevelByRarity.ContainsKey(2));
        Assert.Equal((3243, 40, 10), (table.DestroyBonus.ItemId,
            table.DestroyBonus.MinimumCorrectedGrade, table.DestroyBonus.UpgradeLevelBase));
        Assert.Equal(1.2, table.DestroyBonus.WeightByRarity[3], 5);
        Assert.Equal(4, table.DestroyBonus.GradeCorrectionByRarity[3]);

        var equipment = new PvfEquipmentDefinitionSource(provider);
        var sword = await equipment.GetEquipmentAsync(101010437, default);
        Assert.NotNull(sword);
        Assert.Equal((3, 3, 0, "weapon", (ushort?)45),
            (sword.MinimumLevel, sword.Grade, sword.Rarity,
                sword.EquipmentType, sword.MaxDurability));
        Assert.Null(await equipment.GetEquipmentAsync(int.MaxValue, default));

        Assert.Equal(new EquipmentReinforcementProtectionDefinition(
                EquipmentReinforcementProtectionKind.ResetToZero, 0),
            await source.GetProtectionAsync(7804, default));
        Assert.Equal(new EquipmentReinforcementProtectionDefinition(
                EquipmentReinforcementProtectionKind.RetainLevel, 10),
            await source.GetProtectionAsync(10007840, default));
        Assert.Null(await source.GetProtectionAsync(10004511, default)); // Amplification protection.
        Assert.Null(await source.GetProtectionAsync(10007841, default)); // Super amplification protection.
        Assert.Null(await source.GetProtectionAsync(int.MaxValue, default));
    }

    [Theory]
    [InlineData("short-row")]
    [InlineData("nan")]
    [InlineData("infinity")]
    [InlineData("missing-cost")]
    [InlineData("float-failure-threshold")]
    [InlineData("duplicate-rarity")]
    [InlineData("odd-cost-weights")]
    [InlineData("missing-disjoint")]
    public async Task Malformed_or_missing_normal_table_fails_closed(string defect)
    {
        using var archive = new EquipmentContentArchive(BuildArchive(defect));
        var source = new PvfEquipmentReinforcementDefinitionSource(archive.Provider);
        var table = await source.GetNormalTableAsync(default);
        Assert.Null(table);
    }

    [Fact]
    public async Task Valid_synthetic_table_preserves_all_nineteen_columns_and_sparse_rarity_maps()
    {
        using var archive = new EquipmentContentArchive(BuildArchive());
        var source = new PvfEquipmentReinforcementDefinitionSource(archive.Provider);
        var table = await source.GetNormalTableAsync(default);
        Assert.NotNull(table);
        Assert.Single(table.Rows);
        Assert.Equal(19, table.Rows[0].Columns.Count);
        Assert.Equal((1, 10000, 2, 1, 3037, 10), Row(table, 1));
        Assert.Equal(10, table.DestroyLevelByRarity[0]);
        Assert.False(table.DestroyLevelByRarity.ContainsKey(2));
    }

    [Fact]
    public async Task Malformed_equipment_throws_and_protection_actions_remain_unusable()
    {
        using var archive = new EquipmentContentArchive(BuildArchive());
        var source = new PvfEquipmentReinforcementDefinitionSource(archive.Provider);
        var equipment = new PvfEquipmentDefinitionSource(archive.Provider);
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await equipment.GetEquipmentAsync(9001, default));
        Assert.Null(await source.GetProtectionAsync(9002, default));
        Assert.Null(await source.GetProtectionAsync(9003, default));
        Assert.Contains("upgrade", (await equipment.GetEquipmentAsync(9004, default))!.ImpossibleContents);
    }

    [Fact]
    public async Task Missing_archive_sections_and_empty_item_lists_do_not_supply_definitions()
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("etc", "unrelated.etc").Tag("[other]").Int(1).End();
        builder.AddScript("equipment", "equipment.lst").End();
        builder.AddScript("stackable", "stackable.lst").End();
        using var archive = new EquipmentContentArchive(builder);
        var source = new PvfEquipmentReinforcementDefinitionSource(archive.Provider);
        Assert.Null(await source.GetNormalTableAsync(default));
        Assert.Null(await source.GetProtectionAsync(9002, default));
    }

    private static (int, int, int, int, int, int) Row(
        EquipmentReinforcementTable table, int level)
    {
        var row = table.Rows[level - 1];
        return (row.TargetLevel, row.FailureThreshold, row.PenaltyType,
            row.PenaltyValue, row.MaterialItemId, row.MaterialCount);
    }

    private static PvfArchiveBuilder BuildArchive(string? defect = null)
    {
        var builder = new PvfArchiveBuilder();
        var script = builder.AddScript("etc", "upgrade.etc")
            .Tag("[table]").Tag("[table type]").Quoted("normal");
        for (var index = 0; index < (defect == "short-row" ? 18 : 19); index++)
        {
            if (defect == "nan" && index == 6) script.Single(float.NaN);
            else if (defect == "infinity" && index == 6) script.Single(float.PositiveInfinity);
            else if (defect == "float-failure-threshold" && index == 7) script.Single(10000f);
            else if (index == 7) script.Int(10000);
            else if (index == 8) script.Int(2);
            else if (index == 9) script.Int(1);
            else if (index == 10) script.Int(3037);
            else if (index == 11) script.Int(10);
            else script.Int(index);
        }
        script.Tag("[/table]")
            .Tag("[notice]").Int(12)
            .Tag("[cost weights by rarity]");
        for (var index = 0; index < 7; index++) script.Single(0.5f);
        script.Tag("[type]");
        for (var index = 0; index < 12; index++) script.Single(1.2f);
        script.Tag("[destroy level by rarity]").Quoted("common").Int(10);
        if (defect == "duplicate-rarity") script.Quoted("common").Int(11);
        script.Tag("[max upgrade level by rarity]").Quoted("common").Int(50);
        if (defect != "missing-disjoint")
            script.Tag("[disjoint]")
                .Tag("[disjoint bonus item]").Int(3243)
                .Tag("[equip level const]").Int(40)
                .Tag("[upgrade failed bonus weight by rarity]").Quoted("rare").Single(1.2f)
                .Tag("[upgrade const for bonus item count]").Int(10)
                .Tag("[correction grade by rarity]").Quoted("common").Int(1)
                .Tag("[/disjoint]");
        script.Tag("[cost weight by upgrade level]").Int(0).Single(0.5f);
        if (defect == "odd-cost-weights") script.Int(1);
        if (defect != "missing-cost") script.Tag("[cost]").Int(0).Int(120);
        script.End();

        builder.AddScript("equipment", "equipment.lst")
            .Int(9001).Quoted("invalid.equ")
            .Int(9004).Quoted("blocked.equ").End();
        builder.AddScript("equipment", "invalid.equ")
            .Tag("[grade]").Int(3)
            .Tag("[rarity]").Int(0)
            .Tag("[minimum level]").Int(3)
            .Tag("[equipment type]").Quoted("[weapon]").Int(17)
            .Tag("[durability]").Int(-1).End();
        builder.AddScript("equipment", "blocked.equ")
            .Tag("[grade]").Int(3)
            .Tag("[rarity]").Int(0)
            .Tag("[minimum level]").Int(3)
            .Tag("[equipment type]").Quoted("[weapon]").Int(17)
            .Tag("[durability]").Int(45)
            .Tag("[impossible contents]").Quoted("[upgrade]")
            .Tag("[/impossible contents]").End();
        builder.AddScript("stackable", "stackable.lst")
            .Int(9002).Quoted("invalid.stk")
            .Int(9003).Quoted("unknown.stk").End();
        builder.AddScript("stackable", "invalid.stk")
            .Tag("[action type]").Quoted("[new protect equipment]").Int(-1)
            .Tag("[/action type]").End();
        builder.AddScript("stackable", "unknown.stk")
            .Tag("[action type]").Quoted("[some other action]")
            .Tag("[/action type]").End();
        return builder;
    }
}
