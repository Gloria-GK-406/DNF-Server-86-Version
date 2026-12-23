using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfEquipmentEffectRuneDefinitionSourceTests
{
    [SkippableFact]
    public async Task Peach_flower_and_removal_runes_parse_their_effect_ids()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentEffectRuneDefinitionSource(provider);

        var warmed = await source.WarmAsync(default);
        Assert.True(warmed >= 1);

        var peach = await source.FindAsync(2682369, default);
        Assert.NotNull(peach);
        Assert.Equal(2682369, peach.RuneItemId);
        Assert.Equal((ushort)1, peach.EffectId);
        Assert.False(peach.IsRemoval);

        var remove = await source.FindAsync(2682371, default);
        Assert.NotNull(remove);
        Assert.Equal(2682371, remove.RuneItemId);
        Assert.Equal((ushort)0, remove.EffectId);
        Assert.True(remove.IsRemoval);

        Assert.Null(await source.FindAsync(1085, default));
        Assert.Null(await source.FindAsync(0, default));
    }
}
