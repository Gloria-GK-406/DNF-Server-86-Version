using Dfo.Pvf.Tests.Support;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Abstractions.Inventory;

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
        var script = builder.AddScript("stackable", "test.stk").Tag("[stackable type]").Quoted("[recipe]").Int(1).Tag("[int data]");
        foreach (var number in data.Split(' ')) script.Int(int.Parse(number));
        script.Tag("[/int data]").End();
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, builder.Build());
            using var provider = new PvfArchiveProvider(new PvfContentOptions { ArchivePath = path });
            Assert.Null(await new PvfRecipeContentSource(provider).GetAsync(9, default));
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
        foreach (var id in new[] { 2631000, 2652000, 10002594, 10002152, 2600054, 5800, 10006448, 5001, 5200 })
            Assert.Null(await recipes.GetAsync(id, default));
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
