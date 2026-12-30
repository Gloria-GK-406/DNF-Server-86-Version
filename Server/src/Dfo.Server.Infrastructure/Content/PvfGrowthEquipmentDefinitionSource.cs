using System.Collections.Frozen;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfGrowthEquipmentDefinitionSource(PvfArchiveProvider provider, PvfActivityStackableIndex stackables)
    : IGrowthEquipmentDefinitionSource
{
    private const string EventPath = "event/chn_event/chn_growthequipmentevent.evt";
    private const string Rewards = "[server growth equipment rewards]";
    private static readonly PvfField<IReadOnlyList<PvfToken>> Box = PvfField.Tokens("[growth equipment box index]");

    private readonly Lazy<GrowthEquipmentDefinition?> definition = new(() => Read(provider, stackables));

    public GrowthEquipmentDefinition? Read() => definition.Value;

    private static GrowthEquipmentDefinition? Read(PvfArchiveProvider provider, PvfActivityStackableIndex stackables)
    {
        if (!provider.IsConfigured) return null;
        var marked = stackables.FindByExtension(Rewards, "[booster selection]")
            .ToDictionary(item => item.ItemId, item => ReadCoupons(item.ItemId, item.Extension));
        var reserved = marked.Keys.ToHashSet();
        var coupons = marked.Values.OfType<GrowthEquipmentCoupons>()
            .SelectMany(pair => new[] { pair.Reinforcement, pair.Permanent }).ToHashSet();
        // A duplicate or conflicting tag fails the eligibility lookup. Its two coupon positions
        // still block ordinary ticket use, without adding or replacing any eligible pair.
        try
        {
            foreach (var (boxId, sections) in stackables.MarkedRoots(Rewards))
            {
                if (marked.GetValueOrDefault(boxId) is not null) continue;
                reserved.Add(boxId);
                foreach (var row in sections.Where(section => section.Name == Rewards))
                    foreach (var token in row.Values.Take(2))
                        if (token is { Kind: PvfTokenKind.Int32, Value: > 0 } && token.Value != boxId)
                            coupons.Add(token.Value);
            }
        }
        catch (Exception error) when (PvfActivityStackableIndex.Unavailable(error)) { }
        try
        {
            if (PvfDocument.TryOpen(provider.Archive, EventPath)?.AtRoot() is { } activity
                && activity.TryRead(Box, PvfRepeats.AsUndeclared, out var values)
                && values is [{ Kind: PvfTokenKind.Int32, Value: > 0 } box])
            {
                // Some releases mix a selection box with a different season's EVT coupons.
                reserved.Add(box.Value);
                return new(box.Value, marked.GetValueOrDefault(box.Value), reserved.ToFrozenSet(), coupons.ToFrozenSet());
            }
        }
        catch (Exception error) when (PvfActivityStackableIndex.Unavailable(error)) { }
        return reserved.Count == 0 ? null : new(null, null, reserved.ToFrozenSet(), coupons.ToFrozenSet());
    }

    private static GrowthEquipmentCoupons? ReadCoupons(int box, PvfSection? declaration) =>
        declaration is
        {
            Name: Rewards,
            Values: [{ Kind: PvfTokenKind.Int32, Value: > 0 } reinforcement, { Kind: PvfTokenKind.Int32, Value: > 0 } permanent],
        } && reinforcement.Value != permanent.Value && reinforcement.Value != box && permanent.Value != box
            ? new(reinforcement.Value, permanent.Value) : null;
}
