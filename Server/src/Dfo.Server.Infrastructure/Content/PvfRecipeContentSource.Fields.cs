using System.Collections.Immutable;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Inventory;

namespace Dfo.Server.Infrastructure.Content;

internal sealed partial class PvfRecipeContentSource
{
    // The inspection pass validates the two grammars, scalar bounds, duplicate and unknown fields.
    // Preserve the input order: slot/debit selection and the reply must agree on material rows.
    private sealed class RecipeFields(PvfArchive archive, IReadOnlyList<PvfSection> sections)
    {
        public IReadOnlyList<PvfToken>? Values(string key) => sections.FirstOrDefault(s => s.Name == key)?.Values;
        public bool Has(string key) => Values(key) is not null;
        public int? Number(string key) => Values(key)?[0].Value;
        public string? Text(string key) => Values(key) is [{ IsString: true } t] ? archive.ResolveString(t.Value) : null;
        public int Suffix => Values("[stackable type]")![1].Value;
        public bool MatchesMode(bool hasEquipmentInput) =>
            !Has("[recipe mode]") || Text("[recipe mode]") == (hasEquipmentInput ? "transform" : "direct");
        public string? Category => Text("[item category]");
        public bool HasConversionFlag => Has(MaintainAbilityField) || Has("[custom upgrade type]") || Has("[use 2nd upgrade table]")
            || Has("[recipe adjustment table]") || Has("[recipe remove forging]") || Has("[recipe remove enchant]");

        public ImmutableArray<RecipeAmount> Inputs() => Values("[int data]") is { } data
            ? Pairs(data, 1, data[0].Value) : Rows("[input item]");

        public ImmutableArray<RecipeAmount> Products() => Values("[int data]") is { } data
            ? [new(data[^3].Value, data[^2].Value)] : Rows("[output item]");

        private ImmutableArray<RecipeAmount> Rows(string tag)
        {
            var data = Values(tag)!;
            return Pairs(data, 0, data.Count / 2);
        }

        private static ImmutableArray<RecipeAmount> Pairs(IReadOnlyList<PvfToken> data, int start, int count)
        {
            var result = ImmutableArray.CreateBuilder<RecipeAmount>(count);
            for (var i = start; i < start + count * 2; i += 2)
                result.Add(new(data[i].Value, data[i + 1].Value));
            return result.MoveToImmutable();
        }

        public bool TryMaking(out ItemMakingRequirement? making)
        {
            making = null;
            if (Values("[minimum itemmaking level]") is not { } values) return true;
            if (values is not [{ IsString: true } category, { Kind: PvfTokenKind.Int32, Value: >= 1 and <= 8 } level])
                return false;
            var name = archive.ResolveString(category.Value);
            if (name is not ("weapon" or "cloth" or "leather" or "larmor" or "harmor" or "plate"
                or "amulet" or "wrist" or "ring" or "support" or "magic stone")) return false;
            making = new(name, level.Value);
            return true;
        }

        public RecipeChance? Chance(bool conversion)
        {
            var rate = Number("[success rate]");
            var millionths = Number("[recipe success ppm]");
            if (rate is null && millionths is null) return null;
            return new(rate ?? 0, Has(FailOutputField) ? Rows(FailOutputField) : [], conversion)
                { SuccessPerMillion = millionths };
        }
    }
}
