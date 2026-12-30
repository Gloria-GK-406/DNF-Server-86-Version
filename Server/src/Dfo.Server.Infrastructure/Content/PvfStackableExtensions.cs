using System.Security.Cryptography;
using System.Text.Json;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>Stock scripts predate the server tags. Interpret their defaults through the same
/// decoder as explicit declarations. Explicit, invalid and duplicate tags all suppress defaults.</summary>
internal static class PvfStackableExtensions
{
    private sealed record Legacy(string Tag, int[] Values, string[] Scripts, int[]? MissingProbabilityList = null)
    {
        internal readonly PvfSection Section = new(Tag, Tokens(Values));
        // A repacked script can lose its byte identity merely by changing the string table.
        // Require an explicit policy before allowing an ordinary, potentially cheaper or tradable fallback.
        internal bool ProtectsNativeFallback => Tag is "[server lock avatar rewards]" or "[server purchase reward pair]"
            or "[server seria luck]" or "[server expansion]" or "[server growth equipment rewards]" or "[server phoenix starter box]";
        internal readonly PvfSection? MissingBuff = MissingProbabilityList is null
            ? null : new("[probability buff list]", Tokens(MissingProbabilityList));

        private static PvfToken[] Tokens(int[] values) => values.Select(value => new PvfToken(PvfTokenKind.Int32, value)).ToArray();
    }

    private static readonly Dictionary<string, Legacy> Stock = LoadStock();
    // Native selectors share the same conflict checks and projection as archive declarations.
    internal static readonly PvfSection WeaknessProtection = new("[server prevent weakness]", []);
    internal static readonly PvfSection ClientEffect = new("[server client effect]", []);
    private static readonly PvfSection Conflict = new("[conflicting server effects]", []);
    internal const string NoDefaults = "[server no defaults]";
    internal static bool IsConflict(PvfSection? value) => ReferenceEquals(value, Conflict);
    internal static bool HasStock(string path) => Stock.ContainsKey(path);

    private static Dictionary<string, Legacy> LoadStock()
    {
        using var data = typeof(PvfStackableExtensions).Assembly.GetManifestResourceStream(
            "Dfo.Server.Infrastructure.Content.StockStackableExtensions.json")
            ?? throw new InvalidDataException("Missing stock stackable declarations.");
        return new(JsonSerializer.Deserialize<Dictionary<string, Legacy>>(data)!, StringComparer.OrdinalIgnoreCase);
    }

    internal static PvfSection? Read(PvfArchive archive, string path, IReadOnlyList<PvfSection> sections) =>
        Read(archive, path, sections, out _);

    internal static PvfSection? Read(PvfArchive archive, string path, IReadOnlyList<PvfSection> sections,
        out PvfSection? missingBuff)
    {
        missingBuff = null;
        // Reusing a stock filename for a new script must not revive a grant. Only unmodified legacy
        // token streams qualify, and even those defer to an explicit declaration or opt-out.
        if (!Stock.TryGetValue(path, out var legacy)) return Resolve(sections, null);
        var index = archive.FindFile(path);
        if (index < 0) return Resolve(sections, null);
        var digest = Convert.ToHexStringLower(SHA256.HashData(archive.GetFileBytes(index)));
        var fallback = legacy.Scripts.Contains(digest, StringComparer.Ordinal) ? legacy.Section
            : legacy.ProtectsNativeFallback ? Conflict : null;
        var result = Resolve(sections, fallback);
        if (ReferenceEquals(result, legacy.Section)) missingBuff = legacy.MissingBuff;
        return result;
    }

    internal static PvfSection? Resolve(IReadOnlyList<PvfSection> sections, PvfSection? legacy)
    {
        PvfSection? result = null;
        var explicitOnly = false;
        foreach (var section in sections)
        {
            if (!section.Name.StartsWith("[server ", StringComparison.OrdinalIgnoreCase)) continue;
            if (section.Name == NoDefaults)
            {
                if (explicitOnly || section.Values.Count != 0) return Conflict;
                explicitOnly = true;
                continue;
            }
            // Unknown tags also suppress legacy grants. A typo must not quietly restore an old effect.
            if (result is not null) return Conflict;
            result = section;
        }
        var selected = explicitOnly ? result : result ?? legacy;
        // These roles each have one native operand shape. Reject a second effect here so that
        // both the generic use reader and the specialized reader see the same invalid policy.
        var mixed = selected?.Name switch
        {
            "[server skill points]" => HasOtherUse(sections),
            "[server level experience percent]" => HasOtherUse(sections, "[increase status type]"),
            "[server card compound]" => HasOtherUse(sections, "[monstercard bind]"),
            "[server persist experience]" => HasOtherUse(sections, "[exp bonus rate]", "[stat change duration]"),
            "[server prevent weakness]" or "[server timed potion]" or "[server reinforcement bonus]" =>
                HasOtherUse(sections, "[stat change duration]"),
            _ => false,
        };
        return mixed ? Conflict : selected;
    }

    internal static bool Enabled(PvfSection? declaration, string name) =>
        declaration?.Name == name && declaration.Values is [] or [{ Kind: PvfTokenKind.Int32, Value: 1 }];

    internal static bool HasType(PvfArchive archive, IReadOnlyList<PvfSection> root, string type, int subtype = 0)
    {
        var found = false;
        foreach (var section in root)
        {
            if (section.Name != "[stackable type]") continue;
            if (found || section.Values is not [{ IsString: true } name, { Kind: PvfTokenKind.Int32 } value]
                || value.Value != subtype || archive.ResolveString(name.Value) != type) return false;
            found = true;
        }
        return found;
    }

    internal static bool PlainConsumable(PvfArchive archive, IReadOnlyList<PvfSection> root, string type, bool allowAction = false, int subtype = 0) =>
        HasType(archive, root, type, subtype)
        && !(allowAction ? HasOtherUse(root, "[action type]") : HasOtherUse(root));

    internal static bool HasOtherUse(IReadOnlyList<PvfSection> root, params ReadOnlySpan<string> operands)
    {
        foreach (var section in root)
            if ((section.Name == "[action type]" || IsAdditionalEffect(section.Name)) && !operands.Contains(section.Name))
                return true;
        return false;
    }

    private static bool IsAdditionalEffect(string tag) =>
        ItemUseRule.IsClientPotionEffectTag(tag) || tag is "[consume item]" or "[increase status type]"
            or "[exp bonus rate]" or "[stat change duration]" or "[monster summons]" or "[event monster summons]"
            or "[shared effect]" or "[booster info]" or "[monstercard bind]" or "[passive object in stackable]";

    internal static QuestGrade? Grade(PvfSection? declaration) => declaration switch
    {
        { Name: "[server quest clear grade]", Values: [{ Kind: PvfTokenKind.Int32, Value: 1 }] } => QuestGrade.Epic,
        { Name: "[server quest clear grade]", Values: [{ Kind: PvfTokenKind.Int32, Value: 2 }] } => QuestGrade.Side,
        _ => null,
    };

    // One legacy recipe kept the old envelope UI action. Explicit copies must use [compound item].
    internal static bool LegacyBeanstalk(PvfSection? extension) =>
        extension is { Name: "[server beanstalk potion]" } && Stock.Values.Any(row => ReferenceEquals(row.Section, extension));

    internal static bool MatchesAction(string action, PvfSection declaration) => action switch
    {
        "[bingo]" => Enabled(declaration, "[server bingo box]"),
        "[lucky balloon item]" => declaration.Name == "[server lucky balloon darts]"
            && declaration.Values.Count == 4 && declaration.Values.All(v => v is { Kind: PvfTokenKind.Int32, Value: > 0 })
            && declaration.Values.Select(v => v.Value).Distinct().Count() == 4,
        "[compound item]" => Enabled(declaration, "[server beanstalk potion]"),
        "[Red envelope item]" => LegacyBeanstalk(declaration),
        "[snorkeling chance item]" => declaration is { Name: "[server snorkeling phase]",
            Values: [{ Kind: PvfTokenKind.Int32, Value: >= 1 and <= 3 }, { Kind: PvfTokenKind.Int32, Value: > 0 }] },
        "[quest clear]" => Grade(declaration) is not null,
        "[any quest clear]" => declaration is { Name: "[server listed quest policy]",
            Values: [{ Kind: PvfTokenKind.Int32, Value: >= 0 and <= 2 }] },
        "[achievement quest clear]" => declaration is { Name: "[server exclude special dungeons]",
            Values: [] or [{ Kind: PvfTokenKind.Int32, Value: 0 or 1 }] },
        _ => false,
    };

    internal static ItemUseRule Apply(ItemUseRule rule, PvfSection? declaration)
    {
        if (declaration is null) return rule;
        if (!rule.IsConsumedOnUse || rule.SharedEffectSelector is not null || rule.ConsumeItems.Count != 0
            || rule.SummonsApc || rule.PotionBuff is not null || rule.OneMatchBuff is not null
            || rule.CountedPotion is not null || rule.ReinforcementPotion is not null || rule.PreventsStreetAssault)
            return Invalid(rule);
        if (rule.Action is not null)
            return MatchesAction(rule.Action, declaration) && rule.ExpBonusRate == 0 && !rule.RootTags.Any(IsAdditionalEffect)
                ? rule : Invalid(rule);
        if (declaration.Name == "[server skill points]" && rule.StackableType == "[etc]" && rule.ExpBonusRate == 0
            && declaration.Values is [{ Kind: PvfTokenKind.Int32, Value: var sp }, { Kind: PvfTokenKind.Int32, Value: var tp }]
            && sp is >= 0 and <= ushort.MaxValue && tp is >= 0 and <= ushort.MaxValue && sp + tp > 0)
            return rule with { SkillPoints = new(sp, tp) };
        // The specific reader validates the payload. Preserve the common usability checks for
        // these operations without granting the item an ordinary right-click effect.
        if (rule.ExpBonusRate == 0 && (declaration.Name, rule.StackableType) switch
        {
            ("[server growth equipment rewards]", "[booster selection]") or
            ("[server purchase reward pair]", "[booster]") => declaration.Values is
                [{ Kind: PvfTokenKind.Int32, Value: > 0 } a, { Kind: PvfTokenKind.Int32, Value: > 0 } b] && a.Value != b.Value,
            ("[server phoenix starter box]", "[booster selection]") or
            ("[server card compound]", "[expert town potion]") or
            ("[server lock avatar rewards]", "[booster]") or
            ("[server seria luck]", "[random upgradable legacy]") => Enabled(declaration, declaration.Name),
            _ => false,
        }) return rule;
        bool? enabled = declaration.Values switch
        {
            [] => true,
            [{ Kind: PvfTokenKind.Int32, Value: 0 or 1 } value] => value.Value == 1,
            _ => null,
        };
        if (enabled is null) return Invalid(rule);
        if (declaration.Name == "[server skill reset]" && rule.StackableType == "[etc]" && rule.ExpBonusRate == 0)
            return rule with { ResetsSkills = enabled.Value };
        if (declaration.Name == "[server level experience percent]" && rule.StackableType == "[etc]" && rule.ExpBonusRate == 0)
            return rule;
        if (rule.StackableType != "[waste]") return Invalid(rule);
        return declaration.Name switch
        {
            "[server revive coin]" when rule.ExpBonusRate == 0 => rule with { GrantsReviveCoin = enabled.Value },
            "[server persist experience]" when rule is { CooltimeGroup: 99, ExpBonusRate: > 0, EffectDurationMilliseconds: > 0 }
                => rule with { PersistExperience = enabled.Value },
            "[server prevent weakness]" when rule is { ExpBonusRate: 0, EffectDurationMilliseconds: > 0 }
                => rule with { PreventsWeakness = enabled.Value },
            "[server client effect]" when rule.ExpBonusRate == 0 => rule with { ClientOnlyEffect = enabled.Value },
            _ => Invalid(rule),
        };
    }

    private static ItemUseRule Invalid(ItemUseRule rule) => rule with { HasUnreadableDeclaration = true };
}
