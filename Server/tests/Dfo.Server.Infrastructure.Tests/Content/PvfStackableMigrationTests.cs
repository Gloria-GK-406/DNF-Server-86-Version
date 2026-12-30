using System.Text.Json;
using Dfo.Pvf.Schema;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

/// <summary>Run with the original archive in PVF_STACKABLE_BASELINE and the output of
/// Tool/PvfStackableMigration in PVF_ARCHIVE_PATH. Neither file is written.</summary>
public sealed class PvfStackableMigrationTests
{
    [SkippableFact]
    public async Task Explicit_declarations_preserve_each_registered_template_across_readers()
    {
        var baseline = Environment.GetEnvironmentVariable("PVF_STACKABLE_BASELINE");
        Skip.If(string.IsNullOrWhiteSpace(baseline), "Set PVF_STACKABLE_BASELINE to the original archive.");
        var target = Environment.GetEnvironmentVariable(PvfContentOptions.PathVariable);
        Assert.True(File.Exists(baseline), $"Missing baseline: {baseline}");
        Assert.True(File.Exists(target), $"Missing migrated archive: {target}");

        var before = new PvfContentOptions { ArchivePath = baseline };
        var after = new PvfContentOptions { ArchivePath = target };
        using var original = new PvfArchiveProvider(before);
        using var migrated = new PvfArchiveProvider(after);
        var paths = PvfListFile.Paths(original.Archive, "stackable/stackable.lst", prefix: "stackable/");
        var actual = PvfListFile.Paths(migrated.Archive, "stackable/stackable.lst", prefix: "stackable/");
        Assert.Equal(paths.OrderBy(x => x.Key), actual.OrderBy(x => x.Key));
        var scripts = paths.Values.Where(PvfStackableExtensions.HasStock).ToArray();
        Assert.NotEmpty(scripts);
        foreach (var path in scripts)
        {
            var source = PvfDocument.TryOpen(original.Archive, path, PvfPreamble.Ignore)!.AtRoot().Sections;
            var output = PvfDocument.TryOpen(migrated.Archive, path, PvfPreamble.Ignore)!.AtRoot().Sections;
            Assert.DoesNotContain(source, section => section.Name == PvfStackableExtensions.NoDefaults);
            Assert.True(output is [.., { Name: PvfStackableExtensions.NoDefaults, Values.Count: 0 }, _],
                $"Missing explicit policy at the end of {path}.");
            var expected = PvfStackableExtensions.Read(original.Archive, path, source);
            Assert.NotNull(expected);
            Assert.False(PvfStackableExtensions.IsConflict(expected));
            Assert.Equal(expected.Name, output[^1].Name);
            Assert.Equal(expected.Values.Select(t => (t.Kind, t.Value)), output[^1].Values.Select(t => (t.Kind, t.Value)));
        }

        var left = new Readers(original, before);
        var right = new Readers(migrated, after);
        foreach (var (id, path) in paths)
        {
            var expected = await left.ProjectAsync(id);
            var received = await right.ProjectAsync(id);
            if (expected == received) continue;
            Assert.Fail($"Template {id} ({path}) changed during migration. Expected {expected}, got {received}.");
        }
    }

    private sealed class Readers(PvfArchiveProvider provider, PvfContentOptions options)
    {
        // ConsumeItems and several native lists use value tuples, whose members are fields.
        private static readonly JsonSerializerOptions ProjectionOptions = new() { IncludeFields = true };
        private readonly PvfItemUseRuleDefinitionSource uses = new(provider);
        private readonly PvfStackableActionDefinitionSource actions = new(provider);
        private readonly PvfCeraShopDefinitionSource shop = new(provider);
        private readonly PvfItemPlacementDefinitionSource placements = new(provider);
        private readonly PvfPackageOpeningDefinitionSource boxes = new(provider, new PvfCeraShopDefinitionSource(provider),
            new PvfItemPlacementDefinitionSource(provider));
        private readonly PvfExperienceItemDefinitionSource experience = new(provider, options);
        private readonly PvfEquipmentQualityDefinitionSource quality = new(provider);
        private readonly PvfItemSocketDefinitionSource sockets = new(provider);
        private readonly PvfEquipmentEnchantContentSource cards = new(provider);
        private readonly PvfInventoryExpansionDefinitionSource expansion = new(provider);

        public async Task<string> ProjectAsync(int id)
        {
            var use = await uses.GetAsync(id, default);
            // Only the declared extension names are new. Compare every other field, including native tags.
            if (use is not null)
                use = use with { RootTags = use.RootTags.Where(t => !t.StartsWith("[server ", StringComparison.Ordinal)).ToArray() };
            return JsonSerializer.Serialize(new
            {
                Use = use,
                Action = await actions.GetAsync(id, default),
                Shop = await shop.GetItemAsync(id, default),
                Package = await boxes.GetAsync(id, default),
                Reward = await boxes.GetRewardAsync(id, default),
                Placement = await placements.GetAsync(id, default),
                Experience = await experience.GetAsync(id, default),
                Quality = await quality.FindAsync(id, default),
                Drill = await sockets.DrillAsync(id, default),
                Binder = await cards.GetBinderTypeAsync(id, default),
                Expansion = await expansion.ItemAsync(id, default),
            }, ProjectionOptions);
        }
    }
}
