using Dfo.Pvf.Schema;
using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfRecipeSpecialTests
{
    [Theory]
    [InlineData(501, 502, 503, 504)]
    [InlineData(700045, 90122, 11, 26)]
    public async Task Linked_compounds_distinguish_the_selected_ingredient_from_the_requested_product(
        int shard, int middle, int catalyst, int final)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(shard).Quoted("piece.stk").Int(middle).Quoted("tier1.stk")
            .Int(catalyst).Quoted("dust.stk").Int(final).Quoted("tier2.stk").End();
        Material(builder, "piece.stk", middle).End();
        Material(builder, "dust.stk").End();
        Compound(Material(builder, "tier1.stk", final), 1, shard, 5).End();
        Compound(Material(builder, "tier2.stk"), 2, catalyst, 3, middle, 1).End();

        using var fixture = new RecipeFixture(builder);
        var recipes = fixture.Recipes;
        var tier2 = Assert.IsType<RecipePlan>(await recipes.GetAsync(middle, default));
        var tier1 = Assert.IsType<RecipePlan>(await recipes.GetByProductAsync(middle, default));
        Assert.True(tier1.MaterialsOnly && tier2.MaterialsOnly);
        Assert.Equal(new RecipeAmount(shard, 5), Assert.Single(tier1.Required));
        Assert.Equal(new RecipeAmount(middle, 1), Assert.Single(tier1.Produced));
        Assert.Equal<RecipeAmount>([new(catalyst, 3), new(middle, 1)], tier2.Required);
        Assert.Equal(new RecipeAmount(final, 1), Assert.Single(tier2.Produced));
        Assert.Same(tier1, await recipes.GetAsync(shard, default));
        Assert.Same(tier2, await recipes.GetByProductAsync(final, default));
        Assert.Null(await recipes.GetByProductAsync(shard, default));
        Assert.Null(await recipes.GetAsync(catalyst, default));
    }

    [Theory]
    [InlineData("count-negative")]
    [InlineData("choice")]
    [InlineData("zero")]
    [InlineData("self")]
    [InlineData("duplicate")]
    [InlineData("unlinked")]
    [InlineData("conflict")]
    [InlineData("missing")]
    [InlineData("conditional")]
    [InlineData("conditional-passive")]
    [InlineData("conditional-product")]
    [InlineData("double-cost")]
    [InlineData("ambiguous-material")]
    [InlineData("ambiguous-product")]
    [InlineData("double-action")]
    public async Task Unsupported_compounds_are_refused_in_both_modes(string scenario)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(7).Quoted("a.stk").Int(8).Quoted("b.stk").Int(9).Quoted("c.stk").End();
        if (scenario is "ambiguous-material" or "ambiguous-product")
            builder.AddScript("equipment", "equipment.lst").Int(scenario == "ambiguous-material" ? 7 : 9).Quoted("collision.equ").End();
        var a = Material(builder, "a.stk", scenario == "unlinked" ? null : 9);
        if (scenario == "conditional") a.Tag("[minimum level]").Int(52);
        if (scenario == "double-action") a.Tag("[action type]").Quoted("[compound item]").Int(9).Tag("[/action type]");
        a.End();
        var b = Material(builder, "b.stk", scenario == "conflict" ? 10 : null);
        if (scenario == "conditional-passive") b.Tag("[custom upgrade type]").Quoted("another");
        b.End();
        var n = scenario switch { "count-negative" => -1, "choice" => 1, _ => 2 };
        var second = scenario switch { "self" => 9, "duplicate" => 7, "missing" => 6, _ => 8 };
        var c = Compound(Material(builder, "c.stk"), n, 7, 2, second, scenario == "zero" ? 0 : 1);
        if (scenario == "double-cost") Compound(c, 1, 7, 3);
        if (scenario == "conditional-product") c.Tag("[recipe success ppm]").Int(500000);
        c.End();
        using var fixture = new RecipeFixture(builder);
        Assert.Null(await fixture.Recipes.GetAsync(7, default));
        Assert.Null(await fixture.Recipes.GetByProductAsync(9, default));
    }

    [SkippableFact]
    public async Task Archive_compounds_accept_fixed_costs_without_guessing_optional_ingredients()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var recipes = new PvfRecipeContentSource(provider);
        foreach (var (material, product, amount) in new[]
        {
            (490001020, 490001021, 4), (490003589, 490003590, 5),
            (490000326, 490000327, 8), (490000598, 490000599, 7)
        })
        {
            var plan = Assert.IsType<RecipePlan>(await recipes.GetAsync(material, default));
            Assert.Same(plan, await recipes.GetByProductAsync(product, default));
            Assert.Equal(new RecipeAmount(material, amount), Assert.Single(plan.Required));
            Assert.Equal(new RecipeAmount(product, 1), Assert.Single(plan.Produced));
        }
        foreach (var product in Enumerable.Range(490001731, 7))
        {
            var plan = Assert.IsType<RecipePlan>(await recipes.GetByProductAsync(product, default));
            var timer = product == 490001731 ? 490001729 : product + 11;
            Assert.Equal<RecipeAmount>([new(product - 1, 1), new(timer, 1)], plan.Required);
            Assert.Same(plan, await recipes.GetAsync(timer, default));
        }
        foreach (var id in new[] { 10006575, 10148059, 10148064, 10149866, 490001949 })
            Assert.Null(await recipes.GetByProductAsync(id, default));
    }

    [SkippableFact]
    public async Task Event_links_all_four_steps_by_key_and_does_not_enable_actual_crafting()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var recipes = new PvfRecipeContentSource(provider);
        var tiers = PvfDocument.Open(provider.Archive, "event/infiniteupgradeevent.evt").Sections
            .Where(s => s.Name == "[level]").ToDictionary(s => s.Values[0].Value,
                s => s.Values.Skip(1).Chunk(2).ToDictionary(pair => pair[0].Value, pair => pair[1].Value));
        for (var n = 0; n < 4; n++)
        {
            var drawing = 10090321 + n;
            var level = 20 + n * 10;
            Assert.Null(await recipes.GetAsync(drawing, default));
            Assert.Equal(28, tiers[level].Count);
            foreach (var (key, source) in tiers[level])
            {
                var result = Assert.IsType<InfiniteUpgradePreview>(recipes.PreviewInfiniteUpgrade(drawing, source, 0, 0));
                Assert.Equal(key, result.EquipmentKey);
                Assert.Equal(tiers[level + 10][key], result.TargetEquipmentId);
                Assert.Equal(level, result.SourceLevel);
                Assert.Equal(level + 10, result.TargetLevel);
            }
        }

        int? Preview(int roll) => recipes.PreviewInfiniteUpgrade(10090324, 101000333, 0, roll)?.Result;
        Assert.Equal(0, Preview(999899));
        Assert.Equal(1, Preview(999900));
        Assert.Equal(1, Preview(999997));
        Assert.Equal(2, Preview(999998));
        Assert.Equal(3, Preview(999999));
        Assert.Null(Preview(-1));
        Assert.Null(Preview(1000000));
        Assert.Null(recipes.PreviewInfiniteUpgrade(10090321, 101000333, 0, 0));
        Assert.Null(recipes.PreviewInfiniteUpgrade(10090324, 101000333, 32, 0));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing-link")]
    [InlineData("wrong-key")]
    [InlineData("collision")]
    [InlineData("wrong-sum")]
    [InlineData("wrong-rank")]
    [InlineData("ambiguous-equipment")]
    [InlineData("duplicate-table")]
    public void Fabricated_event_uses_the_named_recipe_matrix_only_after_validating_dependencies(string scenario)
    {
        const string name = "infinite_upgrade_event_7_level";
        var builder = new PvfArchiveBuilder();
        var index = builder.AddScript("stackable", "stackable.lst").Int(11).Quoted("rare.stk");
        if (scenario == "ambiguous-equipment") index.Int(72).Quoted("collision.stk");
        index.End();
        builder.AddScript("stackable", "rare.stk").Tag("[stackable type]").Quoted("[recipe]").Int(0)
            .Tag("[action type]").Quoted("[infinite upgrade recipe]").Tag("[/action type]")
            .Tag("[custom upgrade type]").Quoted(name).Tag("[maintain ability]").Quoted("infinite upgrade event")
            .Tag("[item category]").Quoted("event").Tag("[/item category]").End();
        builder.AddScript("equipment", "equipment.lst").Int(99).Quoted("from.equ").Int(72).Quoted("to.equ").End();
        builder.AddScript("equipment", "from.equ").Tag("[minimum level]").Int(7).End();
        builder.AddScript("equipment", "to.equ").Tag("[minimum level]").Int(scenario == "wrong-rank" ? 61 : 19).End();
        var evt = builder.AddScript("event", "infiniteupgradeevent.evt")
            .Tag("[upgrade recipe]").Int(7).Int(11).Int(19).Int(0).Tag("[/upgrade recipe]")
            .Tag("[level]").Int(19).Int(scenario == "wrong-key" ? 3 : 2).Int(72).Tag("[/level]")
            .Tag("[level]").Int(7).Int(2).Int(99);
        if (scenario == "collision") evt.Int(2).Int(99);
        evt.Tag("[/level]").End();
        var ordinary = builder.AddScript("etc", "upgrade.etc").Tag("[table]").Tag("[table type]")
            .Quoted(scenario == "missing-link" ? "another" : name);
        for (var i = 0; i < 19; i++) ordinary.Int(1);
        ordinary.Tag("[/table]").End();
        var parameters = builder.AddScript("etc", "serverparameter.etc");
        for (var t = 0; t < (scenario == "duplicate-table" ? 2 : 1); t++)
        {
            parameters.Tag("[recipe custom upgrade table]").Tag("[table type]").Quoted(name);
            for (var level = 0; level < 32; level++)
            {
                parameters.Int(level);
                for (var j = 0; j < 32; j++)
                    parameters.Int(j == level ? 999999 : j == (level + 1) % 32 && scenario != "wrong-sum" ? 1 : 0);
            }
            parameters.Tag("[/recipe custom upgrade table]");
        }
        parameters.End();

        using var fixture = new RecipeFixture(builder);
        var preview = fixture.Recipes.PreviewInfiniteUpgrade(11, 99, 4, 999999);
        if (scenario == "valid")
            Assert.Equal(new InfiniteUpgradePreview(11, 99, 72, 7, 19, 2, name, 4, 5, 999999), preview);
        else Assert.Null(preview);
    }

    private static PvfArchiveBuilder.ScriptWriter Material(PvfArchiveBuilder builder, string path, int? target = null)
    {
        var script = builder.AddScript("stackable", path).Tag("[stackable type]").Quoted("[waste]").Int(0);
        if (target is { } product) script.Tag("[action type]").Quoted("[compound item]").Int(product).Tag("[/action type]");
        return script;
    }

    private static PvfArchiveBuilder.ScriptWriter Compound(PvfArchiveBuilder.ScriptWriter script, int count, params int[] costs)
    {
        script.Tag("[compound need material info]").Tag("[material count]").Int(count).Tag("[materials]");
        foreach (var cost in costs) script.Int(cost);
        return script.Tag("[/materials]").Tag("[/compound need material info]");
    }

    private sealed class RecipeFixture : IDisposable
    {
        private readonly string path = Path.GetTempFileName();
        private readonly PvfArchiveProvider provider;
        public PvfRecipeContentSource Recipes { get; }

        public RecipeFixture(PvfArchiveBuilder builder)
        {
            File.WriteAllBytes(path, builder.Build());
            provider = new(new PvfContentOptions { ArchivePath = path });
            Recipes = new(provider);
        }

        public void Dispose()
        {
            provider.Dispose();
            File.Delete(path);
        }
    }
}
