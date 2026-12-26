using System.Collections.Immutable;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Inventory;

namespace Dfo.Server.Infrastructure.Content;

internal sealed partial class PvfRecipeContentSource
{
    private readonly Dictionary<bool, RecipeAdjustmentTables?> adjustmentTables = [];

    private static bool IsLegacyArmorDrawing(int id) => id is >= 2683677 and <= 2683696
        or >= 10003852 and <= 10003856 or >= 10004141 and <= 10004150 or >= 10005219 and <= 10005243;

    private RecipePlan? ReadEquipmentChange(int drawing, PvfArchive archive, IReadOnlyList<PvfSection> sections,
        IReadOnlyDictionary<int, string> stackables, ImmutableArray<RecipeAmount> inputs, ImmutableArray<RecipeAmount> outputs)
    {
        // Closed list: an unknown condition, probability or extra output must not become a guaranteed conversion.
        if (sections.Any(s => s.Name is not ("[name]" or "[explain]" or "[grade]" or "[rarity]" or "[usable job]"
            or "[/usable job]" or "[attach type]" or "[minimum level]" or "[weight]" or "[price]" or "[icon]"
            or "[icon mark]" or "[flavor text]" or "[field image]" or "[stackable type]" or "[move wav]"
            or "[string data]" or "[/string data]" or "[monster card id]" or "[/monster card id]"
            or "[need material]" or "[/need material]" or "[input item]" or "[/input item]" or "[output item]"
            or "[/output item]" or "[need skill]" or "[/need skill]" or MaintainAbilityField or "[minimum itemmaking level]"
            or "[int data]" or "[/int data]" or "[use 2nd upgrade table]" or "[item category]" or "[/item category]"))
            || sections.GroupBy(s => s.Name).Any(g => g.Count() > 1)) return null;
        IReadOnlyList<PvfToken>? Values(string name) => sections.FirstOrDefault(s => s.Name == name)?.Values;
        string? Text(string name) => Values(name) is [{ IsString: true } token] ? archive.ResolveString(token.Value) : null;

        var legacyArmor = IsLegacyArmorDrawing(drawing);
        if (Values("[need skill]") is { Count: > 0 }
            || Text("[usable job]") != "[all]" && !(legacyArmor && Text("[usable job]") == "[knight]")) return null;
        var category = default(string);
        var difficulty = 0;
        if (Values("[minimum itemmaking level]") is { } making)
        {
            if (making is not [{ IsString: true } key, { Kind: PvfTokenKind.Int32, Value: >= 1 and <= 8 } level])
                return null;
            category = archive.ResolveString(key.Value);
            difficulty = level.Value;
            if (category is not ("weapon" or "cloth" or "leather" or "larmor" or "harmor" or "plate"
                or "amulet" or "wrist" or "ring" or "support" or "magic stone")) return null;
        }

        var second = Values("[item category]") is not null;
        if (second && Text("[item category]") != "use 2nd upgrade table") return null;
        if (legacyArmor)
        {
            if (second || Values("[use 2nd upgrade table]") is not null || Values(MaintainAbilityField) is not null
                || Values("[input item]") is not null || Values("[output item]") is not null
                || Values("[int data]") is not { Count: 7 } encoded || encoded.Any(t => t.Kind != PvfTokenKind.Int32)
                || encoded[0].Value != 1 || encoded[1].Value <= 0 || encoded[2].Value != 1 || encoded[3].Value != 1
                || encoded[4].Value <= 0 || encoded[5].Value != 1 || encoded[6].Value != 0) return null;
            inputs = [new(encoded[1].Value, 1)];
            outputs = [new(encoded[4].Value, 1)];
        }
        else if (Values("[int data]") is { } data)
        {
            // Legacy support/magic-stone drawings use a standalone flag and six encoded material pairs.
            if (second || Values("[use 2nd upgrade table]") is not { Count: 0 }
                || Values("[input item]") is not null || Values("[output item]") is not null
                || data.Count != 17 || data[0].Value != 6 || data[^4].Value != 1 || data[^2].Value != 1 || data[^1].Value != 0
                || data.Any(t => t.Kind != PvfTokenKind.Int32) || data.Take(16).Any(t => t.Value <= 0)) return null;
            inputs = data.Skip(1).Take(12).Chunk(2).Select(p => new RecipeAmount(p[0].Value, p[1].Value)).ToImmutableArray();
            outputs = [new(data[^3].Value, 1)];
            second = true;
        }
        else if (Values("[use 2nd upgrade table]") is not null) return null;
        if (outputs is not [{ Count: 1 } output] || stackables.ContainsKey(output.ItemId)
            || inputs.Where(x => !stackables.ContainsKey(x.ItemId)).ToArray() is not [{ Count: 1 } source]
            || source.ItemId == output.ItemId || inputs.Any(x => x.ItemId == drawing)) return null;

        RecipeAdjustmentTables? tables = null;
        var removesForging = false;
        if (Values(MaintainAbilityField) is not null)
        {
            if (second || Text(MaintainAbilityField) != "normal"
                || drawing is not (>= 10006448 and <= 10006452 or >= 10095691 and <= 10095696 or >= 10096047 and <= 10096052))
                return null;
        }
        else
        {
            // The same category also labels 16 chance drawings without a rate. Require the exact loss declaration.
            const string adjustment = "， 并且装备的强化、 增幅数值会在原材料的数值基础上进行小幅度地调整。";
            switch (Text("[explain]")?.Split(" (", 2)[0])
            {
                case "制作出的装备， 原附魔效果会消失" + adjustment: break;
                case "制作出的装备， 原附魔效果和锻造数值会消失" + adjustment: removesForging = true; break;
                case { } description when legacyArmor
                    && description.Contains("强化和增幅数值会根据", StringComparison.Ordinal)
                    && description.EndsWith("有一定几率增加或减少； 升级后装备的附魔效果消失。", StringComparison.Ordinal): break;
                default: return null;
            }
            if (!adjustmentTables.TryGetValue(second, out tables))
                adjustmentTables[second] = tables = ReadAdjustmentTables(archive, second);
            if (tables is null) return null;
        }
        return new(inputs, outputs) { SingleAttempt = true, EquipmentChange = new(tables, removesForging, category, difficulty) };
    }

    private static RecipeAdjustmentTables? ReadAdjustmentTables(PvfArchive archive, bool second)
    {
        var parameters = PvfDocument.TryOpen(archive, "etc/serverparameter.etc", PvfPreamble.Ignore);
        var reinforcement = Weights(second ? "[recipe upgrade table 2nd]" : "[recipe upgrade table]");
        var amplification = Weights(second ? "[recipe amplify table 2nd]" : "[recipe amplify table]");
        return reinforcement.IsDefaultOrEmpty || amplification.IsDefaultOrEmpty ? null : new(second, reinforcement, amplification);

        ImmutableArray<int> Weights(string name)
        {
            if (parameters?.Sections.Where(s => s.Name == name).ToArray() is not [{ Values: { Count: 1056 } data }]
                || data.Any(t => t.Kind != PvfTokenKind.Int32 || t.Value < 0)) return [];
            var weights = ImmutableArray.CreateBuilder<int>(32 * 32);
            for (var level = 0; level < 32; level++)
            {
                if (data[level * 33].Value != level) return [];
                long sum = 0;
                for (var target = 0; target < 32; target++)
                {
                    var weight = data[level * 33 + 1 + target].Value;
                    // The existing roll source has 10,000 outcomes. Never round finer probabilities.
                    if (weight % 100 != 0) return [];
                    sum += weight;
                    weights.Add(weight);
                }
                if (sum != (level == 31 ? 0 : 1_000_000)) return [];
            }
            return weights.MoveToImmutable();
        }
    }
}
