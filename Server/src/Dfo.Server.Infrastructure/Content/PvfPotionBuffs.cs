using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

internal static class PvfPotionBuffs
{
    internal sealed record Catalog(IReadOnlyDictionary<int, PotionBuffDefinition> Timed,
        IReadOnlyDictionary<int, OneMatchBuffDefinition> Fixed, IReadOnlyDictionary<int, CountedPotionDefinition> Counted,
        IReadOnlySet<int> Declared, IReadOnlyDictionary<int, (PotionBuffKind Kind, int Amount)> Buffs)
    {
        // Old archives can omit an entire native mapping. A malformed or duplicated native row
        // still owns the item and may never be repaired with a compatibility default.
        public PotionBuffDefinition? TimedFor(int itemId, PvfSection? defaultList)
        {
            if (Declared.Contains(itemId)) return Timed.GetValueOrDefault(itemId);
            // The sole historic omission was an epic-drop potion. A repurposed buff is not its replacement.
            return defaultList is not null && ParseOptions(defaultList.Values, Buffs) is { Kind: PotionBuffKind.Epic } old
                ? old : null;
        }
    }

    internal static bool MatchesTimedPotion(PvfArchive archive, IReadOnlyList<PvfSection> root, PvfSection declaration)
    {
        // The event association is a separate content constraint, never a buff type or a schedule.
        if (declaration.Values is not [{ Kind: PvfTokenKind.Int32, Value: >= 0 } expected]
            || !PvfStackableExtensions.HasType(archive, root, "[expert town potion]")) return false;
        var events = root.Where(field => field.Name == "[usable event]").ToArray();
        if (expected.Value == 0 ? events.Length != 0
            : events is not [{ Values: [{ Kind: PvfTokenKind.Int32 } id] }] || id.Value != expected.Value)
            return false;
        return root.Where(field => field.Name == "[stat change duration]").ToArray() is
                [{ Values: [{ Kind: PvfTokenKind.Int32, Value: > 0 }, { IsString: true } target] }]
            && archive.ResolveString(target.Value) == "myself"
            && root.Where(field => field.Name == "[effect maintenance]").ToArray() is [{ Values: var flags }]
            && flags.Count == 4 && flags.All(t => t is { Kind: PvfTokenKind.Int32, Value: 1 });
    }

    private static PotionBuffDefinition? ParseOptions(IReadOnlyList<PvfToken> values,
        IReadOnlyDictionary<int, (PotionBuffKind Kind, int Amount)> buffs)
    {
        if (values.Count is 0 or > 200 || values.Count % 2 != 0) return null;
        var options = new List<PotionBuffOption>();
        var seen = new HashSet<int>();
        PotionBuffKind? kind = null;
        for (var j = 0; j < values.Count; j += 2)
        {
            if (values[j] is not { Kind: PvfTokenKind.Int32, Value: var buffId } ||
                values[j + 1] is not { Kind: PvfTokenKind.Int32, Value: > 0 and <= 100 and var weight } ||
                !seen.Add(buffId) || !buffs.TryGetValue(buffId, out var buff) || kind.HasValue && kind != buff.Kind) return null;
            kind = buff.Kind;
            options.Add(new(buffId, weight, buff.Amount));
        }
        return kind.HasValue && options.Sum(o => o.Weight) == 100 ? new(kind.Value, options.AsReadOnly()) : null;
    }

    public static Catalog Load(PvfArchive archive)
    {
        var counted = new Dictionary<int, CountedPotionDefinition>();
        var matches = new Dictionary<int, OneMatchBuffDefinition>();
        var buffs = new Dictionary<int, (PotionBuffKind Kind, int Amount)>();
        var buffIds = new HashSet<int>();
        var sections = PvfDocument.TryOpen(archive, "etc/variousbufflist.etc", PvfPreamble.Ignore)?.Sections ?? [];
        for (var i = 0; i < sections.Count; i++)
        {
            if (sections[i] is not { Name: "[index]", Values: [{ Kind: PvfTokenKind.Int32, Value: > 0 and var id }, ..] }) continue;
            if (!buffIds.Add(id) || sections[i].Values.Count != 1)
            {
                buffs.Remove(id);
                counted.Remove(id);
                matches.Remove(id);
                continue;
            }
            var effects = new Dictionary<string, int>(StringComparer.Ordinal);
            var oneMatch = false;
            var eligible = false;
            var timedType = false;
            int groups = 0, types = 0;
            var historic = false;
            int uses = 0, low = 0, high = 0, exclusion = 0;
            var valid = true;
            while (i + 1 < sections.Count && sections[i + 1].Name is not ("[/index]" or "[index]"))
            {
                var field = sections[++i];
                if (field.Name == "[system group]") groups++;
                if (field is { Name: "[system group]", Values: [{ IsString: true, Value: var group }] })
                {
                    eligible = archive.ResolveString(group) == "random_box_buff";
                    historic = archive.ResolveString(group) == "historic site";
                }
                if (field.Name == "[type]")
                {
                    types++;
                    timedType = field.Values is [{ IsString: true } durationType]
                        && archive.ResolveString(durationType.Value) == "expire_time"
                        && i + 1 < sections.Count && sections[i + 1] is { Name: "[param]", Values:
                            [{ Kind: PvfTokenKind.Int32, Value: 0 }, { Kind: PvfTokenKind.Int32, Value: 0 }] };
                    uses = field.Values is [{ IsString: true, Value: var type }]
                        && archive.ResolveString(type) == "dungeon_one_match"
                        && i + 1 < sections.Count && sections[i + 1] is { Name: "[param]", Values:
                            [{ Kind: PvfTokenKind.Int32, Value: > 0 and var count }, { Kind: PvfTokenKind.Int32, Value: 0 }] }
                        ? count : 0;
                    oneMatch = uses == 1;
                }
                if (field is { Name: "[apply dungeon type]", Values: [{ IsString: true, Value: var filter },
                    { Kind: PvfTokenKind.Int32, Value: > 0 and var min }, { Kind: PvfTokenKind.Int32, Value: var max }] }
                    && archive.ResolveString(filter) == "level")
                    (low, high) = (min, max);
                if (field is { Name: "[overlab ban group]", Values: [{ Kind: PvfTokenKind.Int32, Value: var ban }] })
                    exclusion = ban;
                if (field.Name != "[name]") continue;
                if (field.Values is not [{ IsString: true, Value: var name }] || i + 1 >= sections.Count ||
                    sections[i + 1] is not { Name: "[param]", Values: [{ Kind: PvfTokenKind.Int32, Value: > 0 and <= 10000 and var amount }] }
                    || !effects.TryAdd(archive.ResolveString(name), amount))
                    valid = false;
            }
            if (i + 1 >= sections.Count || sections[i + 1] is not { Name: "[/index]", Values: [] }
                || groups > 1 || types > 1) continue;
            if (valid && oneMatch && effects.TryGetValue("hunter_exp_rate", out var hunter)
                && effects.Keys.All(key => key is "hunter_exp_rate" or "attack_speed" or "cast_speed"
                    or "move_speed" or "village_move_speed"))
                matches[id] = new(id, hunter);
            if (valid && historic && uses > 0 && low > 0 && high >= low && effects.Count == 1)
            {
                if (exclusion == 1 && effects.TryGetValue("dungeon_clear_exp_rate", out var clear))
                    counted[id] = new(id, CountedPotionKind.ClearExperience, clear, uses, low, high);
                if (exclusion == 2 && uses == 1 && effects.TryGetValue("boss_drop_rate", out var drop))
                    counted[id] = new(id, CountedPotionKind.BossEquipment, drop, uses, low, high);
            }
            if (!eligible || !timedType || !valid) continue;
            if (effects.Count == 1)
            {
                var (key, amount) = effects.Single();
                var kind = key switch
                {
                    "epic_rarity_item_drop_rate" => PotionBuffKind.Epic,
                    "item_usual_upgrade_success_rate" => PotionBuffKind.Reinforcement,
                    "village_move_speed" => PotionBuffKind.TownSpeed,
                    "dungeon_clear_exp_rate" => PotionBuffKind.ClearExperience,
                    _ => (PotionBuffKind?)null
                };
                if (kind.HasValue) buffs[id] = (kind.Value, amount);
            }
            else if (effects.Count == 7 && effects.ContainsKey("physical_attack") && effects.ContainsKey("physical_defence")
                && effects.ContainsKey("magical_attack") && effects.ContainsKey("magical_defence")
                && effects.ContainsKey("attack_speed") && effects.ContainsKey("cast_speed") && effects.ContainsKey("move_speed"))
                buffs[id] = (PotionBuffKind.DungeonStats, effects["physical_attack"]);
        }

        var result = new Dictionary<int, PotionBuffDefinition>();
        var mapping = PvfDocument.TryOpen(archive, "etc/variousbuffstackablelist.etc", PvfPreamble.Ignore)?.Sections ?? [];
        var countedItems = new Dictionary<int, CountedPotionDefinition>();
        var fixedBuffs = new Dictionary<int, OneMatchBuffDefinition>();
        var declared = new HashSet<int>();
        for (var i = 0; i < mapping.Count; i++)
        {
            if (mapping[i] is not { Name: "[index]", Values: [{ Kind: PvfTokenKind.Int32, Value: > 0 and var item }, ..] }) continue;
            if (!declared.Add(item) || mapping[i].Values.Count != 1)
            {
                result.Remove(item);
                countedItems.Remove(item);
                fixedBuffs.Remove(item);
                continue;
            }
            if (i + 3 < mapping.Count && mapping[i + 1] is { Name: "[buff list]",
                    Values: [{ Kind: PvfTokenKind.Int32, Value: var fixedId }] }
                && mapping[i + 2] is { Name: "[/buff list]", Values: [] }
                && mapping[i + 3] is { Name: "[/index]", Values: [] })
            {
                if (matches.TryGetValue(fixedId, out var match)) fixedBuffs[item] = match;
                if (counted.TryGetValue(fixedId, out var potion)) countedItems[item] = potion;
            }
            if (i + 3 < mapping.Count && mapping[i + 1].Name == "[probability buff list]"
                && mapping[i + 2] is { Name: "[/probability buff list]", Values: [] }
                && mapping[i + 3] is { Name: "[/index]", Values: [] }
                && ParseOptions(mapping[i + 1].Values, buffs) is { } timed)
                result[item] = timed;
        }
        return new(result, fixedBuffs, countedItems, declared, buffs);
    }
}
