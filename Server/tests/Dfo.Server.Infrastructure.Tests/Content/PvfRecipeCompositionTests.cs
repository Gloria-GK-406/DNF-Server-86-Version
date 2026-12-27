using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfRecipeCompositionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Gold_rows_are_separate_from_stack_costs_in_either_grammar(bool encoded)
    {
        var builder = Templates();
        var script = Drawing(builder);
        if (encoded) script.Tag("[int data]").Int(4);
        else script.Tag("[input item]");
        script.Int(0).Int(12).Int(10).Int(2).Int(0).Int(8).Int(10).Int(1);
        if (encoded) script.Int(1).Int(11).Int(1).Int(0);
        else script.Tag("[output item]").Int(11).Int(1);
        script.End();
        var plan = Assert.IsType<RecipePlan>(await Read(builder));
        Assert.Equal(20, plan.GoldCost);
        Assert.Equal(new RecipeAmount(10, 3), Assert.Single(plan.Required));
    }

    [Theory]
    [InlineData(0, 1, 11)]
    [InlineData(-1, 2, 11)]
    [InlineData(int.MaxValue, 1, 11)]
    [InlineData(1, 1, 0)]
    public async Task Invalid_gold_or_zero_product_never_compiles(int first, int second, int product)
    {
        foreach (var encoded in new[] { true, false })
        {
            var builder = Templates();
            var script = Drawing(builder);
            if (encoded) script.Tag("[int data]").Int(2);
            else script.Tag("[input item]");
            script.Int(0).Int(first).Int(0).Int(second);
            if (encoded) script.Int(1).Int(product).Int(1).Int(0);
            else script.Tag("[output item]").Int(product).Int(1);
            script.End();
            Assert.Null(await Read(builder));
        }
    }

    [Fact]
    public async Task Zero_id_cannot_be_a_failure_reward()
    {
        var builder = Templates();
        Drawing(builder).Tag("[input item]").Int(0).Int(123).Tag("[output item]").Int(11).Int(1)
            .Tag("[success rate]").Int(5000).Tag("[fail output]").Int(0).Int(25).End();
        Assert.Null(await Read(builder));
    }

    [Theory]
    [InlineData(91, true)]
    [InlineData(90400123, false)]
    public async Task A_new_drawing_can_combine_difficulty_profession_chance_refund_and_broadcast(int drawing, bool encoded)
    {
        var builder = Templates(drawing);
        var script = builder.AddScript("stackable", $"test-{drawing}.stk")
            .Tag("[recipe disjointer level]").Int(11)
            .Tag("[explain]").Quoted($"unrelated text {drawing}")
            .Tag("[fail output]").Int(10).Int(2)
            .Tag("[stackable type]").Quoted("[recipe]").Int(1)
            .Tag("[minimum itemmaking level]").Quoted("weapon").Int(4);
        if (encoded) script.Tag("[int data]").Int(1).Int(10).Int(5).Int(1).Int(22).Int(1).Int(0);
        else script.Tag("[output item]").Int(22).Int(1).Tag("[input item]").Int(10).Int(5);
        script.Tag("[recipe success ppm]").Int(1).Tag("[broadcast type]").Int(1).End();

        var plan = Assert.IsType<RecipePlan>(await Read(builder, drawing));
        Assert.Equal(new RecipeAmount(22, 1), Assert.Single(plan.Produced));
        Assert.Equal(new RecipeAmount(10, 5), Assert.Single(plan.Required));
        Assert.True(plan.SingleAttempt && plan.Broadcast);
        Assert.Equal(11, plan.DisjointerLevel);
        Assert.Equal(new ItemMakingRequirement("weapon", 4) { RollReinforcement = true }, plan.ItemMaking);
        var chance = Assert.IsType<RecipeChance>(plan.Chance);
        Assert.False(chance.MaintainAbility);
        Assert.Equal(1, chance.ThresholdPerMillion);
        Assert.Equal(new RecipeAmount(10, 2), Assert.Single(chance.FailOutputs));
        Assert.Null(plan.EquipmentChange);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(10000)]
    public async Task Stackable_success_count_is_independent_of_attempt_count(int probability)
    {
        var builder = Templates();
        Drawing(builder).Tag("[broadcast type]").Int(1)
            .Tag("[input item]").Int(10).Int(3).Tag("[output item]").Int(11).Int(7)
            .Tag("[success rate]").Int(probability).End();

        var plan = Assert.IsType<RecipePlan>(await Read(builder));
        Assert.True(plan.SingleAttempt && plan.Broadcast);
        Assert.Equal(new RecipeAmount(11, 7), Assert.Single(plan.Produced));
        var chance = Assert.IsType<RecipeChance>(plan.Chance);
        Assert.Equal(probability * 100, chance.ThresholdPerMillion);
        Assert.Empty(chance.FailOutputs);
        Assert.False(chance.MaintainAbility);
    }

    [Fact]
    public async Task A_refund_on_failure_does_not_imply_a_new_seal_on_success()
    {
        var builder = Templates();
        Drawing(builder).Tag("[input item]").Int(20).Int(1).Tag("[output item]").Int(22).Int(1)
            .Tag("[maintain ability]").Quoted("normal").Tag("[success rate]").Int(1000)
            .Tag("[fail output]").Int(20).Int(1).Int(10).Int(1).End();
        var plan = Assert.IsType<RecipePlan>(await Read(builder));
        Assert.Equal(new RecipeEquipmentChange(null, false, null, 0), plan.EquipmentChange);
        Assert.True(plan.Chance?.MaintainAbility);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public async Task Primary_is_not_assumed_to_be_the_first_piece_and_losses_are_independent(int enchant, int forging)
    {
        var builder = Templates();
        Drawing(builder).Tag("[input item]").Int(20).Int(1).Int(10).Int(3).Int(21).Int(1)
            .Tag("[recipe primary item]").Int(21).Tag("[output item]").Int(22).Int(1)
            .Tag("[recipe remove forging]").Int(forging).Tag("[maintain ability]").Quoted("normal")
            .Tag("[success rate]").Int(3000).Tag("[fail output]").Int(21).Int(1).Int(10).Int(2)
            .Tag("[minimum itemmaking level]").Quoted("weapon").Int(8)
            .Tag("[recipe remove enchant]").Int(enchant).Tag("[broadcast type]").Int(1).End();

        var plan = Assert.IsType<RecipePlan>(await Read(builder));
        Assert.True(plan.SingleAttempt && plan.Broadcast);
        Assert.Null(plan.ItemMaking);
        Assert.Equal(new RecipeEquipmentChange(null, forging == 1, "weapon", 8)
            { PrimaryItemId = 21, RemovesEnchanting = enchant == 1 }, plan.EquipmentChange);
        var chance = Assert.IsType<RecipeChance>(plan.Chance);
        Assert.True(chance.MaintainAbility);
        Assert.Equal(300000, chance.ThresholdPerMillion);
        Assert.Equal<RecipeAmount>([new(21, 1), new(10, 2)], chance.FailOutputs);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Explicit_table_supports_new_template_pairs_and_preserves_millionth_weights(int number)
    {
        var builder = Templates();
        Drawing(builder).Tag("[input item]").Int(20).Int(1).Tag("[output item]").Int(22).Int(1)
            .Tag("[recipe adjustment table]").Int(number).Tag("[recipe success ppm]").Int(999999).End();
        Adjustment(builder, number);
        var plan = Assert.IsType<RecipePlan>(await Read(builder));
        var change = Assert.IsType<RecipeEquipmentChange>(plan.EquipmentChange);
        Assert.True(change.RemovesEnchanting);
        Assert.False(change.RemovesForging);
        var tables = Assert.IsType<RecipeAdjustmentTables>(change.Tables);
        Assert.Equal(number == 2, tables.Second);
        Assert.Equal(1, tables.Reinforcement[0]);
        Assert.Equal(999999, tables.Reinforcement[1]);
        Assert.Equal(1, tables.Amplification[30 * 32]);
        Assert.Equal(0, tables.Amplification[31 * 32]);
        var chance = Assert.IsType<RecipeChance>(plan.Chance);
        Assert.True(chance.MaintainAbility);
        Assert.Equal(999999, chance.ThresholdPerMillion);
        Assert.Empty(chance.FailOutputs);
    }

    [Theory]
    [InlineData(5, "transform", true)]
    [InlineData(5, null, true)]
    [InlineData(2, null, true)]
    [InlineData(2, "transform", true)]
    [InlineData(5, "direct", false)]
    [InlineData(2, "direct", false)]
    [InlineData(1, "transform", true)]
    [InlineData(5, "invalid", false)]
    [InlineData(3, "transform", false)]
    public async Task Equipment_modes_must_agree_with_the_materials(int code, string? mode, bool expected)
    {
        var builder = Templates();
        var script = builder.AddScript("stackable", "test-91.stk")
            .Tag("[stackable type]").Quoted("[recipe]").Int(code)
            .Tag("[input item]").Int(20).Int(1).Int(10).Int(4).Int(21).Int(1)
            .Tag("[recipe primary item]").Int(21).Tag("[output item]").Int(22).Int(1)
            .Tag("[maintain ability]").Quoted("normal").Tag("[recipe remove enchant]").Int(1)
            .Tag("[recipe success ppm]").Int(300000).Tag("[fail output]").Int(21).Int(1).Int(10).Int(2);
        if (mode is not null) script.Tag("[recipe mode]").Quoted(mode);
        script.End();
        var plan = await Read(builder);
        if (!expected) Assert.Null(plan);
        else Assert.Equal(21, plan?.EquipmentChange?.PrimaryItemId);
    }

    [Theory]
    [InlineData(2, 11, null, true)]
    [InlineData(5, 11, null, true)]
    [InlineData(5, 11, "direct", true)]
    [InlineData(5, 22, null, true)]
    [InlineData(2, 22, "direct", true)]
    [InlineData(2, 11, "transform", false)]
    [InlineData(5, 22, "transform", false)]
    [InlineData(5, 11, "unknown", false)]
    [InlineData(3, 11, null, false)]
    public async Task Only_stackable_materials_make_a_new_product(int code, int product, string? mode, bool valid)
    {
        var builder = Templates();
        var script = builder.AddScript("stackable", "test-91.stk")
            .Tag("[stackable type]").Quoted("[recipe]").Int(code)
            .Tag("[int data]").Int(1).Int(10).Int(4).Int(1).Int(product).Int(product == 11 ? 7 : 1).Int(0);
        if (mode is not null) script.Tag("[recipe mode]").Quoted(mode);
        if (product == 22) script.Tag("[minimum itemmaking level]").Quoted("weapon").Int(3);
        script.End();
        var plan = await Read(builder);
        if (!valid) { Assert.Null(plan); return; }
        Assert.NotNull(plan);
        Assert.Null(plan.EquipmentChange);
        Assert.Equal(new RecipeAmount(product, product == 11 ? 7 : 1), Assert.Single(plan.Produced));
        Assert.Equal(product == 22, plan.ItemMaking?.RollReinforcement ?? false);
    }

    [Theory]
    [InlineData(2, null, true)]
    [InlineData(5, null, true)]
    [InlineData(2, "direct", false)]
    [InlineData(5, "missing table", false)]
    [InlineData(2, "invalid table", false)]
    [InlineData(5, "second category", false)]
    [InlineData(2, "stack product", false)]
    [InlineData(5, "chance", false)]
    public async Task Plain_equipment_upgrade_requires_an_unambiguous_policy(int code, string? defect, bool valid)
    {
        var builder = Templates();
        var script = builder.AddScript("stackable", "test-91.stk")
            .Tag("[stackable type]").Quoted("[recipe]").Int(code)
            .Tag("[input item]").Int(10).Int(3).Int(20).Int(1)
            .Tag("[output item]").Int(defect == "stack product" ? 11 : 22).Int(1);
        if (defect == "direct") script.Tag("[recipe mode]").Quoted("direct");
        if (defect == "second category") script.Tag("[item category]").Quoted("use 2nd upgrade table");
        if (defect == "chance") script.Tag("[success rate]").Int(1000);
        script.End();
        if (defect != "missing table") Adjustment(builder, 1, broken: defect == "invalid table");
        var plan = await Read(builder);
        if (!valid) { Assert.Null(plan); return; }
        Assert.NotNull(plan);
        Assert.True(plan.SingleAttempt);
        Assert.Null(plan.Chance);
        Assert.False(plan.EquipmentChange?.Tables?.Second);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(false, int.MaxValue)]
    [InlineData(true, int.MaxValue)]
    public async Task Repeated_stack_costs_merge_in_order_without_overflow(bool encoded, int extra)
    {
        var builder = Templates();
        var script = Drawing(builder);
        if (encoded) script.Tag("[int data]").Int(3);
        else script.Tag("[input item]");
        script.Int(10).Int(1).Int(11).Int(4).Int(10).Int(extra);
        if (encoded) script.Int(1).Int(22).Int(1).Int(0);
        else script.Tag("[output item]").Int(22).Int(1);
        script.End();
        var plan = await Read(builder);
        if (extra == int.MaxValue) Assert.Null(plan);
        else Assert.Equal<RecipeAmount>([new(10, 3), new(11, 4)], Assert.IsType<RecipePlan>(plan).Required);
    }

    [Theory]
    [InlineData("unproven")]
    [InlineData("category only")]
    [InlineData("bad table")]
    [InlineData("table conflict")]
    [InlineData("policy conflict")]
    [InlineData("unknown mode")]
    [InlineData("wrong primary")]
    [InlineData("ambiguous")]
    [InlineData("duplicate")]
    [InlineData("two pieces")]
    [InlineData("foreign return")]
    [InlineData("twice")]
    [InlineData("missing template")]
    public async Task Unresolved_or_conflicting_equipment_policies_are_rejected(string defect)
    {
        var builder = Templates();
        var script = Drawing(builder).Tag("[input item]").Int(20).Int(defect == "two pieces" ? 2 : 1);
        if (defect == "ambiguous") script.Int(21).Int(1);
        if (defect == "duplicate") script.Int(20).Int(1);
        script.Tag("[output item]").Int(defect == "missing template" ? 23 : 22).Int(1);
        switch (defect)
        {
            case "unproven": break;
            case "category only": script.Tag("[item category]").Quoted("use 2nd upgrade table"); break;
            case "bad table":
                script.Tag("[recipe adjustment table]").Int(1);
                Adjustment(builder, 1, broken: true);
                break;
            case "table conflict":
                script.Tag("[recipe adjustment table]").Int(1).Tag("[use 2nd upgrade table]");
                Adjustment(builder, 1);
                break;
            case "policy conflict":
                script.Tag("[recipe adjustment table]").Int(1).Tag("[maintain ability]").Quoted("normal");
                Adjustment(builder, 1);
                break;
            default:
                script.Tag("[maintain ability]").Quoted(defect == "unknown mode" ? "other" : "normal");
                if (defect == "wrong primary") script.Tag("[recipe primary item]").Int(21);
                if (defect is "foreign return" or "twice")
                    script.Tag("[success rate]").Int(5000).Tag("[fail output]")
                        .Int(defect == "twice" ? 20 : 21).Int(defect == "twice" ? 2 : 1);
                break;
        }
        script.End();
        Assert.Null(await Read(builder));
    }

    [SkippableFact]
    public async Task Type_zero_never_debits_an_equipment_instance_as_a_stack()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfRecipeContentSource(provider);
        foreach (var id in new[] { 8064, 8065, 8066, 8067, 8207, 8208, 10012063, 10012064, 10012115, 10012116 })
            Assert.Null(await source.GetAsync(id, default));
        foreach (var id in new[] { 10093569, 10093570, 10093571, 10100296 })
            Assert.NotNull(await source.GetAsync(id, default));
    }

    private static PvfArchiveBuilder Templates(int drawing = 91)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(drawing).Quoted($"test-{drawing}.stk")
            .Int(10).Quoted("material.stk").Int(11).Quoted("product.stk").End();
        builder.AddScript("stackable", "material.stk").Tag("[name]").Quoted("Material").End();
        builder.AddScript("stackable", "product.stk").Tag("[name]").Quoted("Product").End();
        builder.AddScript("equipment", "equipment.lst").Int(20).Quoted("20.equ").Int(21).Quoted("21.equ")
            .Int(22).Quoted("22.equ").Int(23).Quoted("missing.equ").End();
        foreach (var id in new[] { 20, 21, 22 })
            builder.AddScript("equipment", $"{id}.equ").Tag("[equipment type]").Quoted("[weapon]").Tag("[rarity]").Int(3).End();
        return builder;
    }

    private static PvfArchiveBuilder.ScriptWriter Drawing(PvfArchiveBuilder builder) =>
        builder.AddScript("stackable", "test-91.stk").Tag("[stackable type]").Quoted("[recipe]").Int(1);

    private static void Adjustment(PvfArchiveBuilder builder, int number, bool broken = false)
    {
        var script = builder.AddScript("etc", "serverparameter.etc");
        foreach (var table in new[] { "upgrade", "amplify" })
        {
            script.Tag(number == 1 ? $"[recipe {table} table]" : $"[recipe {table} table 2nd]");
            for (var i = 0; i < 32; i++)
            {
                script.Int(i).Int(i == 31 ? 0 : 1).Int(i == 31 ? 0 : broken && i == 30 ? 999998 : 999999);
                for (var j = 2; j < 32; j++) script.Int(0);
            }
        }
        script.End();
    }

    private static async Task<RecipePlan?> Read(PvfArchiveBuilder builder, int drawing = 91)
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, builder.Build());
            using var provider = new PvfArchiveProvider(new PvfContentOptions { ArchivePath = path });
            return await new PvfRecipeContentSource(provider).GetAsync(drawing, default);
        }
        finally { File.Delete(path); }
    }
}
