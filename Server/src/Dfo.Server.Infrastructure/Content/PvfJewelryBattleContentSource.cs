using System.Collections.Frozen;
using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Events;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfJewelryBattleContentSource(PvfArchiveProvider provider, PvfActivityStackableIndex index)
    : IJewelryBattleContentSource
{
    private readonly Lazy<JewelryBattleContent?> content = new(() => LoadArchive(provider, index));

    public JewelryBattleContent? Load() => content.Value;

    private static JewelryBattleContent? LoadArchive(PvfArchiveProvider provider, PvfActivityStackableIndex index)
    {
        if (!provider.IsConfigured) return null;
        try
        {
            var root = PvfDocument.TryOpen(provider.Archive, "event/chn_event/chn_jewelrybattle.evt", PvfPreamble.Ignore)?.AtRoot();
            if (root is null || root.Read(PvfField.Int32List("[entrance item]")) is not [> 0 and var ticket, > 0 and var cost]
                || root.Read(PvfField.Int32("[max enterance count]")) is not (> 0 and var limit)
                || !index.IsPassiveMaterial(ticket)) return null;
            var scores = root.Read(PvfField.Int32List("[play score Reward List]"));
            var milestones = root.Read(PvfField.Int32List("[accumulate Join Reward List]"));
            if (scores.Count == 0 || scores.Count % 3 != 0 || milestones.Count == 0 || milestones.Count % 3 != 0
                || scores.Any(value => value <= 0) || milestones.Any(value => value <= 0)) return null;

            var coins = new Dictionary<int, int>();
            var awards = new Dictionary<int, int>();
            for (var i = 0; i < scores.Count; i += 3)
            {
                if (scores[i + 1] != scores[1] || i > 0 && scores[i] <= scores[i - 3]) return null;
                coins.Add(scores[i], scores[i + 2]);
            }
            for (var i = 0; i < milestones.Count; i += 3)
            {
                if (milestones[i] != i / 3 + 1 || i > 0 && milestones[i + 1] <= milestones[i - 2]) return null;
                awards.Add(milestones[i + 1], milestones[i + 2]);
            }
            return new(ticket, cost, limit, index.SingleMaterial(ticket), scores[1],
                coins.ToFrozenDictionary(), awards.ToFrozenDictionary());
        }
        catch (Exception error) when (PvfActivityStackableIndex.Unavailable(error)) { return null; }
    }
}
