using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfEquipmentDrawingTests
{
    [SkippableFact]
    public async Task A21_uses_distinct_upgrade_tables_and_never_promotes_probability_or_unknown_drawings()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var recipes = new PvfRecipeContentSource(provider);
        var first = Assert.IsType<RecipeAdjustmentTables>((await recipes.GetAsync(2647008, default))?.EquipmentChange?.Tables);
        var second = Assert.IsType<RecipeAdjustmentTables>((await recipes.GetAsync(10093316, default))?.EquipmentChange?.Tables);
        Assert.False(first.Second);
        Assert.True(second.Second);
        Assert.Equal(200000, first.Reinforcement[10 * 32 + 7]);
        Assert.Equal(350000, second.Reinforcement[10 * 32 + 7]);
        Assert.Equal(300000, second.Amplification[10 * 32 + 7]);
        var encoded = Assert.IsType<RecipePlan>(await recipes.GetAsync(2652000, default));
        Assert.Same(second, encoded.EquipmentChange?.Tables);
        Assert.Equal(new RecipeAmount(440343, 1), encoded.Required[0]);
        Assert.Equal(new RecipeAmount(445000, 1), Assert.Single(encoded.Produced));
        var inherited = Assert.IsType<RecipePlan>(await recipes.GetAsync(10096050, default));
        Assert.Equal(new RecipeEquipmentChange(null, false, "support", 8), inherited.EquipmentChange);
        Assert.Null(inherited.Chance);
        Assert.DoesNotContain(inherited.Required, x => x.ItemId == 10093974);
        foreach (var id in new[] { 2651300, 2651343, 10093321, 10093760, 5539, 10003594, 10005320, 2749216, 2647302 })
            Assert.Null(await recipes.GetAsync(id, default));
    }

    [Theory]
    [InlineData("[int data]")]
    [InlineData("[fail output]")]
    [InlineData("[custom upgrade type]")]
    [InlineData("[maintain ability]")]
    [InlineData("[item category]")]
    [InlineData("[minimum itemmaking level]")]
    public async Task Conflicting_or_malformed_declarations_cannot_inherit(string extra)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(10006451).Quoted("sample.stk").End();
        builder.AddScript("stackable", "sample.stk").Tag("[stackable type]").Quoted("[recipe]").Int(1)
            .Tag("[usable job]").Quoted("[all]").Tag("[maintain ability]").Quoted("normal")
            .Tag("[input item]").Int(400340152).Int(1).Tag("[output item]").Int(400340153).Int(1)
            .Tag(extra).Int(1).End();
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, builder.Build());
            using var provider = new PvfArchiveProvider(new PvfContentOptions { ArchivePath = path });
            Assert.Null(await new PvfRecipeContentSource(provider).GetAsync(10006451, default));
        }
        finally { File.Delete(path); }
    }
}
