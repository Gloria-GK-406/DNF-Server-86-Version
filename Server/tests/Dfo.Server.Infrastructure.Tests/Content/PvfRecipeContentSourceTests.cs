using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Infrastructure.Tests.Content;
public sealed class PvfRecipeContentSourceTests
{
    [Theory]
    [InlineData("1 10 1 1 20 1")]
    [InlineData("1 10 1 1 20 1 0 0")]
    [InlineData("1 10 1 1 20 1 1")]
    [InlineData("1 10 0 1 20 1 0")]
    [InlineData("1 0 10 1 20 1 0")]
    [InlineData("1 10 1 2 20 1 0")]
    [InlineData("2147483647 10 1 1 20 1 0")]
    public async Task Malformed_or_conditional_encoded_drawing_is_refused(string data)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(9).Quoted("test.stk").Int(10).Quoted("material.stk").End();
        builder.AddScript("stackable", "material.stk").Tag("[name]").Quoted("Material").End();
        var script = builder.AddScript("stackable", "test.stk").Tag("[stackable type]").Quoted("[recipe]").Int(1).Tag("[int data]");
        foreach (var number in data.Split(' ')) script.Int(int.Parse(number));
        script.Tag("[/int data]").End();
        Assert.Null(await ReadDrawing(builder));
    }

    private static async Task<RecipePlan?> ReadDrawing(PvfArchiveBuilder builder)
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, builder.Build());
            using var provider = new PvfArchiveProvider(new PvfContentOptions { ArchivePath = path });
            return await new PvfRecipeContentSource(provider).GetAsync(9, default);
        }
        finally { File.Delete(path); }
    }

    [SkippableFact]
    public async Task Ordinary_drawings_decode_exactly_and_conditional_ones_never_fall_back()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var recipes = new PvfRecipeContentSource(provider);
        var encoded = Assert.IsType<RecipePlan>(await recipes.GetAsync(2749497, default));
        Assert.Equal(new RecipeAmount(2749496, 4), Assert.Single(encoded.Required));
        Assert.Equal(new RecipeAmount(2749502, 3), Assert.Single(encoded.Produced));
        var plain = Assert.IsType<RecipePlan>(await recipes.GetAsync(5092, default));
        Assert.Equal(new[] { new RecipeAmount(3245, 10), new RecipeAmount(3262, 100) }, plain.Required);
        Assert.Equal(new RecipeAmount(1183, 1), Assert.Single(plain.Produced));
        Assert.True((await recipes.GetAsync(7089, default))?.SingleAttempt);
        Assert.Equal(9, (await recipes.GetAsync(9405, default))?.DisjointerLevel);
        Assert.Null(plain.ItemMaking);
        var potion = Assert.IsType<RecipePlan>(await recipes.GetAsync(5001, default));
        Assert.Equal(new RecipeAmount(1006, 30), Assert.Single(potion.Produced));
        Assert.Null(potion.EquipmentChange);
        var sword = Assert.IsType<RecipePlan>(await recipes.GetAsync(5200, default));
        Assert.Equal(new RecipeAmount(27020, 1), Assert.Single(sword.Produced));
        Assert.False(sword.EquipmentChange?.Tables?.Second);
        var bracelet = Assert.IsType<RecipePlan>(await recipes.GetAsync(10002152, default));
        Assert.Equal(500000, bracelet.GoldCost);
        Assert.Empty(bracelet.Required);
        Assert.Equal(new RecipeAmount(2747859, 1), Assert.Single(bracelet.Produced));
        var crystal = Assert.IsType<RecipePlan>(await recipes.GetAsync(5103, default));
        Assert.Equal(500, crystal.GoldCost);
        Assert.Equal(new RecipeAmount(3239, 3), Assert.Single(crystal.Required));
        foreach (var id in new[] { 5074, 5086, 10003019, 10004004, 2651300, 10002594, 2600054, 5800, 10003594,
            2654516, 2655005, 5384, 5385 })
            Assert.Null(await recipes.GetAsync(id, default));
    }

    [SkippableFact]
    public async Task Equipment_drawings_keep_their_own_difficulty_and_costs_in_both_formats()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var recipes = new PvfRecipeContentSource(provider);
        var explicitPlan = Assert.IsType<RecipePlan>(await recipes.GetAsync(10087140, default));
        Assert.Equal(new ItemMakingRequirement("weapon", 1) { RollReinforcement = true }, explicitPlan.ItemMaking);
        Assert.True(explicitPlan.SingleAttempt);
        Assert.Null(explicitPlan.Chance);
        Assert.Equal(new RecipeAmount(104000205, 1), Assert.Single(explicitPlan.Produced));
        Assert.Equal<RecipeAmount>([new(3037, 100), new(3153, 12), new(3050, 4), new(3162, 4), new(3166, 3), new(3174, 1)],
            explicitPlan.Required);
        var encoded = Assert.IsType<RecipePlan>(await recipes.GetAsync(2631000, default));
        Assert.Equal(new ItemMakingRequirement("weapon", 5), encoded.ItemMaking);
        Assert.True(encoded.SingleAttempt);
        Assert.Equal(new RecipeAmount(510013, 1), Assert.Single(encoded.Produced));
        Assert.Equal<RecipeAmount>([new(3037, 200), new(3155, 60), new(3240, 10), new(3164, 3), new(3166, 38), new(3174, 2)],
            encoded.Required);
        Assert.Equal(new ItemMakingRequirement("weapon", 2) { RollReinforcement = true }, (await recipes.GetAsync(5211, default))?.ItemMaking);
        Assert.Equal(new ItemMakingRequirement("cloth", 1) { RollReinforcement = true }, (await recipes.GetAsync(10087628, default))?.ItemMaking);
        Assert.Equal(5, (await recipes.GetAsync(9404, default))?.DisjointerLevel);
    }

    [SkippableFact]
    public async Task A21_item_making_outputs_match_equipment_templates_and_drop_pool_drawings_can_be_unsealed()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var archive = provider.Archive;
        var recipes = new PvfRecipeContentSource(provider);
        var use = new PvfItemUseRuleDefinitionSource(provider);
        var placement = new PvfItemPlacementDefinitionSource(provider);
        var rewards = new PvfPackageOpeningDefinitionSource(provider, new PvfCeraShopDefinitionSource(provider), placement);
        var equipment = PvfListFile.Paths(archive, "equipment/equipment.lst", prefix: "equipment/");
        var magic = new PvfEquipmentMagicSealContentSource(provider);
        var unseal = new EquipmentMagicSealRuleService(magic, NullLogger<EquipmentMagicSealRuleService>.Instance);
        var pool = new PvfDropItemPoolSource(provider).Load(DropItemFamily.Stackable);
        var drops = pool.Band(new(0, 100), DropRarity.Rare).Select(x => x.ItemId).ToHashSet();
        int encoded = 0, plain = 0, dropped = 0, magical = 0, reinforced = 0, unreinforced = 0;
        foreach (var (id, path) in PvfListFile.Paths(archive, "stackable/stackable.lst"))
        {
            var sections = PvfDocument.TryOpen(archive, "stackable/" + path, PvfPreamble.Ignore)?.Sections;
            if (sections is null || !sections.Any(s => s.Name == "[minimum itemmaking level]")) continue;
            var plan = await recipes.GetAsync(id, default);
            if (plan is null || plan.EquipmentChange is not null)
            {
                Assert.DoesNotContain(id, drops);
                continue;
            }
            Assert.NotNull(plan.ItemMaking);
            if (plan.ItemMaking.RollReinforcement) reinforced++; else unreinforced++;
            Assert.True(plan.SingleAttempt);
            Assert.False(plan.MaterialsOnly);
            Assert.Null(plan.Chance);
            if (sections.Any(s => s.Name == "[int data]")) encoded++; else plain++;
            Assert.True(await use.GetAsync(id, default) is { IsReadable: true, IsConsumedOnUse: true });
            foreach (var cost in plan.Required)
                Assert.Equal(ItemWorldClass.Interchangeable, (await placement.GetAsync(cost.ItemId, default))?.WorldClass);
            var output = Assert.Single(plan.Produced);
            Assert.Equal(1, output.Count);
            var grant = await rewards.GetRewardAsync(output.ItemId, default);
            Assert.NotNull(grant);
            Assert.True(grant.Supported);
            Assert.Equal(ItemWorldClass.Equipment, grant.Placement.WorldClass);
            Assert.Equal(BusinessInventorySpace.CarriedEquipment, grant.Placement.Destination.Space);
            // 510013 and other Chronicle templates omit [minimum level]. Compare the actual grant
            // with the root equipment fields without requiring unrelated upgrade metadata.
            var template = PvfDocument.TryOpen(archive, equipment[output.ItemId], PvfPreamble.Ignore)?.AtRoot().Sections;
            Assert.NotNull(template);
            var attach = Assert.Single(template, s => s.Name == "[attach type]");
            var durability = template.SingleOrDefault(s => s.Name == "[durability]")?.Values.Single().Value ?? 0;
            Assert.Equal(durability, grant.Durability);
            Assert.Equal(archive.ResolveString(attach.Values.Single().Value) == "[sealing]", grant.Sealed);
            if (!template.Any(s => s.Name == "[random option]" && s.Values is [{ Value: 1 }]))
            {
                Assert.DoesNotContain(id, drops);
                continue;
            }
            magical++;
            Assert.True(plan.ItemMaking.RollReinforcement);
            if (drops.Contains(id)) dropped++;
            var roll = await unseal.DecideAsync(output.ItemId, [new(0, 0, 0), new(0, 0, 0), new(0, 0, 0)], null, id, default);
            Assert.Equal(EquipmentMagicSealRejection.None, roll.Rejection);
            Assert.NotEmpty(roll.Options!);
        }
        Assert.Equal((4074, 2825, 1216, 760), (encoded, plain, magical, dropped));
        Assert.Equal((2503, 4396), (reinforced, unreinforced));
    }

    [Theory]
    [InlineData(2, "[weapon]", 1, true)]
    [InlineData(5, "[weapon]", 1, false)]
    [InlineData(2, "[title name]", 1, false)]
    [InlineData(2, "[coat avatar]", 1, null)]
    [InlineData(2, "[weapon]", 2, true)]
    [InlineData(2, "[weapon]", 5, true)]
    [InlineData(2, "[weapon]", 3, null)]
    [InlineData(7, "[weapon]", 1, null)]
    public async Task Reinforcement_uses_product_metadata_only_for_ordinary_equipment(int rarity, string type,
        int mode, bool? expected)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(9).Quoted("test.stk").Int(10).Quoted("material.stk").End();
        builder.AddScript("stackable", "material.stk").Tag("[name]").Quoted("Material").End();
        builder.AddScript("equipment", "equipment.lst").Int(20).Quoted("a.equ").End();
        builder.AddScript("equipment", "a.equ").Tag("[rarity]").Int(rarity).Tag("[equipment type]").Quoted(type).Int(1).End();
        builder.AddScript("stackable", "test.stk").Tag("[stackable type]").Quoted("[recipe]").Int(mode)
            .Tag("[rarity]").Int(5).Tag("[input item]").Int(10).Int(1).Tag("[output item]").Int(20).Int(1)
            .Tag("[minimum itemmaking level]").Quoted("weapon").Int(1).End();
        var plan = await ReadDrawing(builder);
        if (expected is null) Assert.Null(plan);
        else Assert.Equal(expected, plan?.ItemMaking?.RollReinforcement);
    }

    [Theory]
    [InlineData("unknown", 1)]
    [InlineData("weapon", 0)]
    [InlineData("weapon", 9)]
    [InlineData("weapon", 1, "[minimum itemmaking level]")]
    [InlineData("weapon", 1, "[item category]")]
    [InlineData("weapon", 1, "[maintain ability]")]
    [InlineData("weapon", 1, "[input item]")]
    [InlineData("weapon", 1, "[need skill]")]
    [InlineData("weapon", 1, null, 20, 21)]
    [InlineData("weapon", 1, null, 10, 10)]
    [InlineData("weapon", 1, null, 10, 99)]
    [InlineData("weapon", 1, null, 10, 20, 2)]
    public async Task Invalid_item_making_never_falls_back_to_ordinary_crafting(string category, int level,
        string? extra = null, int input = 10, int output = 20, int count = 1)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(9).Quoted("test.stk").Int(10).Quoted("material.stk").End();
        builder.AddScript("stackable", "material.stk").Tag("[name]").Quoted("Material").End();
        builder.AddScript("equipment", "equipment.lst").Int(20).Quoted("a.equ").Int(21).Quoted("b.equ").End();
        builder.AddScript("equipment", "a.equ").Tag("[rarity]").Int(2).Tag("[equipment type]").Quoted("[weapon]").Int(1).End();
        builder.AddScript("equipment", "b.equ").Tag("[rarity]").Int(2).Tag("[equipment type]").Quoted("[weapon]").Int(1).End();
        var script = builder.AddScript("stackable", "test.stk").Tag("[stackable type]").Quoted("[recipe]").Int(1)
            .Tag("[int data]").Int(1).Int(input).Int(1).Int(1).Int(output).Int(count).Int(0).Tag("[/int data]")
            .Tag("[minimum itemmaking level]").Quoted(category).Int(level);
        if (extra == "[minimum itemmaking level]") script.Tag(extra).Quoted(category).Int(level);
        else if (extra == "[item category]") script.Tag(extra).Quoted("use 2nd upgrade table");
        else if (extra != null) script.Tag(extra).Int(1);
        script.End();
        Assert.Null(await ReadDrawing(builder));
    }

    [SkippableFact]
    public async Task Pure_amplification_drawing_returns_exact_requirements_and_output()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var recipe = await new PvfRecipeContentSource(provider).GetAsync(1287, default);
        Assert.NotNull(recipe); Assert.Equal(new[] { new RecipeAmount(3244, 25), new RecipeAmount(3262, 100) }, recipe.Required);
        Assert.Equal(new RecipeAmount(1286, 1), Assert.Single(recipe.Produced));
        Assert.Null(await new PvfRecipeContentSource(provider).GetAsync(1286, default));
        var reward = await new PvfPackageOpeningDefinitionSource(provider, new PvfCeraShopDefinitionSource(provider), new PvfItemPlacementDefinitionSource(provider)).GetRewardAsync(1286, default);
        Assert.NotNull(reward); Assert.True(reward.Supported); Assert.Equal(1000, reward.Placement.StackLimit);
    }
}
