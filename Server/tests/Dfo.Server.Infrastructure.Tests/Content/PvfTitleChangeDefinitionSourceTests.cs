using Dfo.Server.Abstractions.Content;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfTitleChangeDefinitionSourceTests
{
    [SkippableFact]
    public async Task Arad_title_change_tables_load_declared_2015_gothic_threads_and_skip_absent_items()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfTitleChangeDefinitionSource(provider);

        var warmed = await source.WarmAsync(default);
        Assert.Equal(3, warmed);

        var thread = await source.FindAsync(10007724, default);
        Assert.NotNull(thread);
        Assert.Equal([400330031, 400330032], thread.Targets.Select(t => t.TargetItemId));
        var angel = Assert.Single(thread.Targets, t => t.TargetItemId == 400330031);
        Assert.Equal(10_000, angel.SuccessRate);
        Assert.Equal([
            new TitleChangeWeightedResult(400330032, 98),
            new TitleChangeWeightedResult(400330033, 1),
            new TitleChangeWeightedResult(400330034, 1),
        ], angel.SuccessResults);
        Assert.Equal([new TitleChangeWeightedResult(400330033, 100)], angel.FailureResults);

        var eventThread = await source.FindAsync(10005036, default);
        Assert.NotNull(eventThread);
        Assert.Equal([400330031, 400330032], eventThread.Targets.Select(t => t.TargetItemId));

        var gorgeous = await source.FindAsync(10007725, default);
        Assert.NotNull(gorgeous);
        Assert.Equal([400330031, 400330032, 400330033, 400330034], gorgeous.Targets.Select(t => t.TargetItemId));
        Assert.All(gorgeous.Targets, target => Assert.Equal(0, target.SuccessRate));
        Assert.Equal([new TitleChangeWeightedResult(400330033, 100)],
            gorgeous.Targets.Single(t => t.TargetItemId == 400330031).FailureResults);
        Assert.Equal([new TitleChangeWeightedResult(400330034, 100)],
            gorgeous.Targets.Single(t => t.TargetItemId == 400330032).FailureResults);
        Assert.Equal([new TitleChangeWeightedResult(400330034, 100)],
            gorgeous.Targets.Single(t => t.TargetItemId == 400330033).FailureResults);
        Assert.Equal([new TitleChangeWeightedResult(400330033, 100)],
            gorgeous.Targets.Single(t => t.TargetItemId == 400330034).FailureResults);

        Assert.Null(await source.FindAsync(10014778, default));
        Assert.Null(await source.FindAsync(10015205, default));
        Assert.Null(await source.FindAsync(490700080, default));
        Assert.Null(await source.FindAsync(1085, default));
    }
}
