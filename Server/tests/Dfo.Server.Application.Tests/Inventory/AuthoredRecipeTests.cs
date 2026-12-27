using System.Text.Json;
using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

// Independent author supplied the raw script rows and the expected inventories.
// The archive is synthetic. Placement and grants use the real templates for the referenced items.
public sealed class AuthoredRecipeTests
{
    private sealed record Example(int Id, string File, JsonElement[][] Fields, int[][] Stock,
        int Roll, int[][] After, bool Rejected, int GoldSpent = 0);

    private static readonly int[] Templates = [3153, 3154, 3155, 3174, 1183];

    [SkippableFact]
    public async Task New_scripts_follow_the_published_guide_from_PVF_through_commit()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        var data = Path.Combine(AppContext.BaseDirectory, "Inventory", "AuthoredRecipes.json");
        var samples = JsonSerializer.Deserialize<Example[]>(await File.ReadAllTextAsync(data), JsonSerializerOptions.Web)!;
        Assert.NotEmpty(samples);
        Assert.Distinct(samples.Select(x => x.Id));
        var builder = new PvfArchiveBuilder();
        var list = builder.AddScript("stackable", "stackable.lst");
        foreach (var id in Templates) list.Int(id).Quoted($"{id}.stk");
        foreach (var e in samples) list.Int(e.Id).Quoted(e.File);
        list.End();
        foreach (var id in Templates)
            builder.AddScript("stackable", $"{id}.stk").Tag("[stackable type]").Quoted("[material]").Int(0).End();
        foreach (var e in samples)
        {
            var script = builder.AddScript("stackable", e.File);
            foreach (var row in e.Fields)
            {
                script.Tag(row[0].GetString()!);
                foreach (var value in row.Skip(1))
                    if (value.ValueKind == JsonValueKind.String) script.Quoted(value.GetString()!);
                    else script.Int(value.GetInt32());
            }
            script.End();
        }
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, builder.Build());
            using var archive = new PvfArchiveProvider(new PvfContentOptions { ArchivePath = path });
            var recipes = new PvfRecipeContentSource(archive);
            foreach (var e in samples)
            {
                try { await Verify(e, archive, recipes); }
                catch (Exception ex) { throw new InvalidOperationException($"Recipe {e.Id}: {recipes.ExplainRejection(e.Id)}", ex); }
            }
        }
        finally { File.Delete(path); }
    }

    private static async Task Verify(Example e, PvfArchiveProvider archive, PvfRecipeContentSource recipes)
    {
        using var f = new ShopFixture(s =>
        {
            s.AddSingleton<IRecipeContentSource>(recipes);
            s.AddSingleton<IItemUseRuleDefinitionSource>(new PvfItemUseRuleDefinitionSource(archive));
            s.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>();
            s.AddSingleton<IRecipeChanceRollSource>(new Roll(e.Roll));
        }, useArchive: true);
        f.SetLevel(86);
        await f.Seed(101, e.Id, 1);
        var placements = f.Services.GetRequiredService<IItemPlacementDefinitionSource>();
        var indices = new Dictionary<BusinessInventorySpace, int>();
        foreach (var pair in e.Stock)
        {
            Assert.Contains(pair[0], Templates);
            var placement = Assert.IsType<ItemPlacement>(await placements.GetAsync(pair[0], default));
            var space = placement.Destination.Space;
            var index = indices.GetValueOrDefault(space);
            indices[space] = index + 1;
            await f.Seed(A21InventoryLayout.ToGameSlot(new(space, index)).Index, pair[0], pair[1], placement.ItemKind);
        }
        async Task Craft() => await OpeningDomainTestDriver.Recipe(f, f.Session, new(BusinessInventorySpace.Consumable, 36), 1);
        var inspection = recipes.Inspect(e.Id);
        if (e.Rejected)
        {
            Assert.Null(inspection.Plan);
            Assert.False(string.IsNullOrEmpty(inspection.Diagnostic));
            await Assert.ThrowsAsync<OpeningRejectedException>(Craft);
        }
        else await Craft();
        Assert.Equal(100000 - e.GoldSpent, f.Gold);
        Assert.Equal(e.Rejected ? 1 : 0, f.Count(e.Id));
        var expected = e.After.ToDictionary(x => x[0], x => x[1]);
        foreach (var id in Templates)
            Assert.Equal(expected.GetValueOrDefault(id), f.Count(id));
    }

    private sealed class Roll(int value) : IRecipeChanceRollSource
    {
        public int Next() => throw new InvalidOperationException();
        public int NextMillion() => value;
    }
}
