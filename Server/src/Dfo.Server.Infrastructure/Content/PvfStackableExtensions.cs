using System.Text.Json;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>Stock scripts predate the server tags. Interpret their defaults through the same
/// decoder as explicit declarations. Explicit, invalid and duplicate tags all suppress defaults.</summary>
internal static class PvfStackableExtensions
{
    private static readonly Dictionary<string, PvfSection> Stock = LoadStock();
    private static readonly PvfSection Conflict = new("[conflicting server effects]", []);

    private static Dictionary<string, PvfSection> LoadStock()
    {
        using var data = typeof(PvfStackableExtensions).Assembly.GetManifestResourceStream(
            "Dfo.Server.Infrastructure.Content.StockStackableExtensions.json")
            ?? throw new InvalidDataException("Missing stock stackable declarations.");
        var entries = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int[]>>>(data)!;
        return entries.ToDictionary(entry => entry.Key, entry =>
        {
            var (name, values) = entry.Value.Single();
            return new PvfSection(name, values.Select(value => new PvfToken(PvfTokenKind.Int32, value)).ToArray());
        }, StringComparer.OrdinalIgnoreCase);
    }

    internal static PvfSection? Read(string path, IReadOnlyList<PvfSection> sections)
    {
        PvfSection? result = null;
        foreach (var section in sections)
        {
            if (section.Name is not ("[server persist experience]" or "[server prevent weakness]"
                or "[server skill points]" or "[server pet rename]" or "[server quest clear grade]" or "[server client effect]"
                or "[server reinforcement bonus]" or "[server listed quest policy]" or "[server exclude special dungeons]")) continue;
            if (result is not null) return Conflict;
            result = section;
        }
        return result ?? Stock.GetValueOrDefault(path);
    }

    internal static QuestGrade? Grade(PvfSection? declaration) => declaration switch
    {
        { Name: "[server quest clear grade]", Values: [{ Kind: PvfTokenKind.Int32, Value: 1 }] } => QuestGrade.Epic,
        { Name: "[server quest clear grade]", Values: [{ Kind: PvfTokenKind.Int32, Value: 2 }] } => QuestGrade.Side,
        _ => null,
    };

    internal static bool MatchesAction(string action, PvfSection declaration) => action switch
    {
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
            return MatchesAction(rule.Action, declaration) && rule.ExpBonusRate == 0
                ? rule : Invalid(rule);
        if (declaration.Name == "[server skill points]" && rule.StackableType == "[etc]" && rule.ExpBonusRate == 0
            && declaration.Values is [{ Kind: PvfTokenKind.Int32, Value: var sp }, { Kind: PvfTokenKind.Int32, Value: var tp }]
            && sp is >= 0 and <= ushort.MaxValue && tp is >= 0 and <= ushort.MaxValue && sp + tp > 0)
            return rule with { SkillPoints = new(sp, tp) };
        bool? enabled = declaration.Values switch
        {
            [] => true,
            [{ Kind: PvfTokenKind.Int32, Value: 0 or 1 } value] => value.Value == 1,
            _ => null,
        };
        if (enabled is null) return Invalid(rule);
        if (declaration.Name == "[server pet rename]" && rule.StackableType == "[creature]" && rule.ExpBonusRate == 0)
            return rule with { PetRenameCard = enabled.Value };
        if (rule.StackableType != "[waste]") return Invalid(rule);
        return declaration.Name switch
        {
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
