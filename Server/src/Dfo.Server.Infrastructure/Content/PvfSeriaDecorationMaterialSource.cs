using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Events;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfSeriaDecorationMaterialSource(PvfArchiveProvider provider, PvfActivityStackableIndex index)
    : ISeriaDecorationMaterialSource
{
    private readonly Lazy<IReadOnlyList<int>?> materials = new(() => Read(provider, index));

    public IReadOnlyList<int>? Load() => materials.Value;

    private static IReadOnlyList<int>? Read(PvfArchiveProvider provider, PvfActivityStackableIndex index)
    {
        if (!provider.IsConfigured) return null;
        try
        {
            var root = PvfDocument.TryOpen(provider.Archive, "event/seriaroomdecoanimation.evt")?.AtRoot();
            if (root is null || !root.TryRead(PvfField.Int32List("[using item]"), PvfRepeats.AsUndeclared, out var pairs)
                || pairs.Count == 0 || pairs.Count % 2 != 0) return null;
            var candidates = index.Find("[seria room deco]", "[etc]")
                .Where(item => item.Action.Count == 1 && item.Extension is null).Select(item => item.ItemId).ToHashSet();
            var byStage = new int[pairs.Count / 2];
            for (var i = 0; i < pairs.Count; i += 2)
            {
                var stage = pairs[i];
                var id = pairs[i + 1];
                if (stage < 1 || stage > byStage.Length || byStage[stage - 1] != 0 || !candidates.Contains(id))
                    return null;
                byStage[stage - 1] = id;
            }
            return Array.AsReadOnly(byStage);
        }
        catch (Exception error) when (PvfActivityStackableIndex.Unavailable(error)) { return null; }
    }
}
