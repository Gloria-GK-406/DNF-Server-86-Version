using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfLotteryDefinitionCacheTests
{
    [SkippableFact]
    public async Task Startup_caches_every_pot_and_reads_without_an_open_archive()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var ids = new List<int>();
        var legacyIds = new List<int>();
        foreach (var row in PvfListFile.Read(provider.Archive, "stackable/stackable.lst"))
        {
            var index = provider.Archive.FindFile("stackable/" + row.RelativePath);
            if (index < 0) continue;
            var script = provider.Archive.OpenScript(index);
            var nextIsType = false;
            while (script.Read(out var token))
            {
                if (nextIsType)
                {
                    var type = token.IsString ? provider.Archive.ResolveString(token.Value) : null;
                    if (type is "[upgradable legacy]" or "[legacy]" or "[stackable legacy]") ids.Add(row.Id);
                    if (type is "[legacy]" or "[stackable legacy]") legacyIds.Add(row.Id);
                    break;
                }
                nextIsType = token.Kind == PvfTokenKind.Identifier
                    && provider.Archive.ResolveString(token.Value) == "[stackable type]";
            }
        }
        Assert.NotEmpty(ids);
        var source = new PvfPackageOpeningDefinitionSource(provider,
            new PvfCeraShopDefinitionSource(provider), new PvfItemPlacementDefinitionSource(provider));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.InitializeAsync(new(true)).AsTask());
        Assert.Equal(ids.Count, await source.InitializeAsync());
        var definitions = new Dictionary<int, OpeningPackageDefinition>();
        foreach (var id in ids) definitions.Add(id, Assert.IsType<OpeningPackageDefinition>(await source.GetAsync(id, default)));
        provider.Dispose();
        Assert.Equal(ids.Count, await source.InitializeAsync());
        Assert.Contains("-999", Assert.Throws<Dfo.Server.Data.Inventory.OpeningRejectedException>(() => source.GetRequired(-999)).Message);
        Assert.Equal(98002, source.GetRequired(7110).CumulativeWeights[^1]);
        var legacy = source.GetRequired(7000);
        Assert.Equal(14, Assert.Single(legacy.Pools).Choices.Length);
        Assert.All(legacy.Pools[0].Choices, choice => Assert.Equal(1, choice.Reward.Count));
        Assert.Equal(4950, legacy.CumulativeWeights[^2]);
        Assert.Equal(100000, legacy.CumulativeWeights[^1]);
        Assert.Equal(6014, legacy.Pools[0].Choices[^1].Reward.ItemId);
        Assert.Equal(30, source.GetRequired(7106).Pools[0].Choices[0].Reward.Count);
        Assert.Contains(7000, legacyIds);
        Assert.Contains(7106, legacyIds);
        foreach (var id in legacyIds)
        {
            var pot = source.GetRequired(id);
            Assert.Empty(pot.Diagnostics);
            Assert.True(pot.CumulativeWeights[^1] > 0);
        }
        foreach (var id in ids)
        {
            var definition = await source.GetAsync(id, default);
            Assert.Same(definitions[id], definition);
            Assert.Same(definition, source.GetRequired(id));
            if (!definition!.CumulativeWeights.IsEmpty)
                Assert.Equal(definition.Pools[0].Choices.Sum(x => (long)x.Weight), definition.CumulativeWeights[^1]);
            Assert.Equal(OpeningPackageKind.Lottery, definition!.Kind);
        }
    }
}
