using System.Collections.Frozen;
using System.Collections.Immutable;
using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Data.Events;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfSnorkelingContentSource(PvfArchiveProvider provider, PvfActivityStackableIndex index)
    : ISnorkelingContentSource
{
    private readonly Lazy<SnorkelingDefinition?> definition = new(() => Read(provider, index));

    public SnorkelingDefinition? Load() => definition.Value;

    private static SnorkelingDefinition? Read(PvfArchiveProvider provider, PvfActivityStackableIndex index)
    {
        if (!provider.IsConfigured) return null;
        try
        {
            var upgrades = index.Find("[snorkeling upgrade item]")
                .Where(row => row is { Action.Count: 1, Extension: null }).Take(2).ToArray();
            if (upgrades is not [var upgrade]) return null;
            var phases = new Dictionary<int, SnorkelingPhase>();
            var ticketsByCoral = new Dictionary<int, int>();
            var roles = new HashSet<int> { upgrade.ItemId };
            const string action = "[snorkeling chance item]";
            foreach (var row in index.Find(action))
            {
                if (row.Extension is not { } declaration) continue;
                if (row.Action.Count != 1 || !PvfStackableExtensions.MatchesAction(action, declaration)) return null;
                var phase = declaration.Values[0].Value;
                var offer = declaration.Values[1].Value;
                // The representative offer names this phase's coral even in the original archive,
                // where chance tickets do not yet have a purchase price.
                if (!roles.Add(row.ItemId) || !roles.Add(offer)
                    || index.OpenStackable(offer)?.AtRoot().Read(PvfField.Int32List("[need material]"))
                        is not [> 0 and var currency, > 0]
                    || !roles.Add(currency) || !index.IsPassiveMaterial(currency)
                    || !ticketsByCoral.TryAdd(currency, row.ItemId)
                    || !phases.TryAdd(phase, new(row.ItemId, offer))) return null;
            }
            if (phases.Count == 0) return null;

            var root = PvfDocument.TryOpen(provider.Archive, "event/chn_event/chn_snorkeling.evt", PvfPreamble.Ignore)?.AtRoot();
            if (root is null) return null;
            var rewards = root.Read(PvfField.Int32List("[reward list]"));
            if (rewards.Count != 20 || rewards.Any(n => n <= 0) || rewards[0] != rewards[10]
                || !ticketsByCoral.TryGetValue(rewards[0], out var ticket)) return null;
            var boxes = rewards.Where((_, position) => position % 2 == 0 && position is not (0 or 10)).ToHashSet();
            if (boxes.Overlaps(roles)) return null;
            var regular = Group("[mask probability]", 0);
            var outfitted = Group("[mask probability equip avatar]", 10);
            return regular is not null && outfitted is not null
                ? new(upgrade.ItemId, phases.ToFrozenDictionary(), regular, outfitted) : null;

            SnorkelingRewardGroup? Group(string field, int start)
            {
                const int levels = SnorkelingContent.MaxEquipmentLevel + 1;
                const int fish = 4;
                var rows = root.ReadAll(PvfField.Int32List(field)).ToArray();
                if (rows.Length != fish) return null;
                var items = ImmutableArray.CreateBuilder<SnorkelingReward>(fish + 1);
                for (var i = 0; i <= fish; i++)
                {
                    var id = rewards[start + 2 * i];
                    if (i != 0 && !ValidFish(id, i == fish)) return null;
                    items.Add(new(id, rewards[start + 2 * i + 1]));
                }

                var weights = new int[levels][];
                for (var level = 0; level < levels; level++) weights[level] = new int[fish];
                var seen = new HashSet<int>();
                foreach (var row in rows)
                {
                    if (row.Count != 1 + levels * 2 || row[0] is < 1 or > fish || !seen.Add(row[0])) return null;
                    for (var level = 0; level < levels; level++)
                    {
                        var weight = row[2 + 2 * level];
                        if (row[1 + 2 * level] != level || weight is < 0 or > SnorkelingContent.DrawRange) return null;
                        weights[level][row[0] - 1] = weight;
                    }
                }
                if (weights[0].Sum() != 0 || weights.Skip(1).Any(row => row.Sum() != SnorkelingContent.DrawRange)) return null;
                return new(items.MoveToImmutable(), [.. weights.Select(row => row.ToImmutableArray())]);
            }

            bool ValidFish(int id, bool rare)
            {
                if (index.OpenStackable(id) is not { } box) return false;
                var fields = box.AtRoot().Sections;
                var archive = provider.Archive;
                if (!PvfStackableExtensions.HasType(archive, fields, "[booster]")
                    || fields.Count(s => s.Name == "[booster info]") != 1
                    || fields.Any(s => s.Name is "[action type]" or "[consume item]")) return false;

                // One guaranteed reward per native [etc] pool. Use the opening parser so a
                // malformed group or a lottery cannot masquerade as a guaranteed coral prize.
                box.Read(PvfField.Marker("[booster info]"));
                box.Read(PvfField.Marker("[/booster info]"));
                var package = PvfPackageOpeningDefinitionSource.Parse(id, box.Sections, token => archive.ResolveString(token.Value));
                if (package is not { Kind: OpeningPackageKind.Package, Diagnostics.IsEmpty: true,
                        FixedRewards.IsEmpty: true, PurchaseSelectionGroups: 0 }
                    || box.ReadAll(PvfField.Int32List("[etc]")).Count != package.Pools.Length
                    || box.ReadAll(PvfField.Marker("[/etc]")).Count != package.Pools.Length) return false;
                var prizes = new HashSet<int>();
                foreach (var pool in package.Pools)
                {
                    if (pool is not { Draws: 1, Choices: [{ Weight: > 0, Reward.ItemId: var prize }] }
                        || !prizes.Add(prize) || boxes.Contains(prize)) return false;
                    if (prize == rewards[0] || prize == ticket) continue;
                    if (roles.Contains(prize) || index.OpenStackable(prize) is not { } script) return false;
                    var extra = script.AtRoot();
                    if (extra.Read(PvfField.Tokens("[stackable type]")) is not [{ IsString: true }, ..]) return false;
                    // Phase changes rewrite direct pools only. A package expanded during delivery
                    // could inject a different season's currency or ticket after these checks.
                    if (PvfPackageOpeningDefinitionSource.Parse(prize, script.Sections,
                        token => archive.ResolveString(token.Value)).ExpandsWhenGranted) return false;
                    // An unmarked chance ticket may belong to an older season. It cannot
                    // be smuggled into an otherwise valid rare box as an ordinary bonus.
                    if (extra.TryRead(PvfField.Tokens("[action type]", optional: true), out var use)
                        && use is [{ IsString: true } name, ..]
                        && archive.ResolveString(name.Value) is action or "[snorkeling upgrade item]") return false;
                }
                return prizes.Contains(rewards[0]) && prizes.Contains(ticket) == rare;
            }
        }
        catch (Exception error) when (PvfActivityStackableIndex.Unavailable(error)) { return null; }
    }
}
