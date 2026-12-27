using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfRecipeCompositionTests
{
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
    [InlineData(5, null, false)]
    [InlineData(5, "direct", false)]
    [InlineData(2, "direct", false)]
    [InlineData(1, "transform", false)]
    public async Task Equipment_modes_require_matching_permission(int code, string? mode, bool expected)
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
