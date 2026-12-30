using System.Collections.Immutable;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Infrastructure.Content;

internal sealed partial class PvfRecipeContentSource(PvfArchiveProvider provider) : IRecipeContentSource, Dfo.Server.Abstractions.Content.IContentWarmup
{
    internal const string FailOutputField = "[fail output]";
    internal const string MaintainAbilityField = "[maintain ability]";
    internal const string BroadcastTypeField = "[broadcast type]";

    private readonly Lazy<HashSet<int>> reservedProduction = new(() => PvfNpcProductionContentSource.ReservedDrawings(provider));
    private readonly Lock gate = new();
    private readonly Dictionary<int, RecipePlan?> cache = [];
    private IReadOnlyDictionary<int, string>? paths;
    private IReadOnlyDictionary<int, string>? equipment;
    public string Name => "recipe-index";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            PathsIndex(provider.Archive);
            _ = reservedProduction.Value;
            return ValueTask.FromResult(paths.Count);
        }
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(paths), nameof(equipment))]
    private void PathsIndex(PvfArchive archive)
    {
        paths ??= PvfListFile.Paths(archive, "stackable/stackable.lst");
        equipment ??= archive.FindFile("equipment/equipment.lst") < 0
            ? ImmutableDictionary<int, string>.Empty
            : PvfListFile.Paths(archive, "equipment/equipment.lst", prefix: "equipment/");
    }

    public ValueTask<RecipePlan?> GetAsync(int drawingId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (!cache.TryGetValue(drawingId, out var plan)) cache[drawingId] = plan = Read(drawingId);
            return ValueTask.FromResult(plan);
        }
    }

    private RecipePlan? Read(int id)
    {
        var archive = provider.Archive;
        PathsIndex(archive);
        if (equipment.ContainsKey(id) || !paths.TryGetValue(id, out var path)
            || PvfDocument.TryOpen(archive, "stackable/" + path, PvfPreamble.Ignore) is not { } script)
            return null;

        var sections = script.Sections;
        if (!sections.Any(s => s.Name == "[stackable type]" && s.Values.Any(t => t.IsString && archive.ResolveString(t.Value) == "[recipe]")))
            return sections.Any(s => s.Name is "[action type]" or "[compound need material info]")
                ? ReadLinkedCompound(archive, id) : null;
        if (!ValidRecipeFields(archive, sections)) return null;
        var fields = new RecipeFields(archive, sections);
        var inputs = fields.Inputs();
        var products = fields.Products();
        if (products is not [var product] || product.ItemId == id
            || inputs.Any(cost => cost.ItemId == id || cost.ItemId == product.ItemId)
            || !fields.TryMaking(out var making))
            return null;

        // Resolve both the index and the script. A dangling entry or an ID declared in
        // both indexes cannot establish whether to debit an instance or a stack.
        (string Path, bool IsEquipment)? Template(int item)
        {
            var isPiece = equipment.TryGetValue(item, out var file);
            if (isPiece == paths.TryGetValue(item, out var relative)) return null;
            var fullPath = isPiece ? file! : "stackable/" + relative;
            return archive.FindFile(fullPath) >= 0 ? (fullPath, isPiece) : null;
        }

        var gold = 0;
        var pieces = new List<int>();
        // Repeated stack rows are additive (e.g. 5553). Keep first occurrence order and
        // validate the total before narrowing. Two copies of one equipment stay ambiguous.
        var costs = ImmutableArray.CreateBuilder<RecipeAmount>();
        foreach (var group in inputs.GroupBy(x => x.ItemId))
        {
            var total = group.Sum(x => (long)x.Count);
            if (total > int.MaxValue) return null;
            if (group.Key == 0)
            {
                if (reservedProduction.Value.Contains(id)) return null;
                gold = (int)total;
                continue;
            }
            if (Template(group.Key) is not { } material || material.IsEquipment && total != 1) return null;
            costs.Add(new(group.Key, (int)total));
            if (material.IsEquipment) pieces.Add(group.Key);
        }
        if (Template(product.ItemId) is not { } output || output.IsEquipment && product.Count != 1)
            return null;
        if (!fields.MatchesMode(pieces.Count > 0) || pieces.Count > 0 && !output.IsEquipment)
            return null;
        var primary = fields.Number("[recipe primary item]");
        if (pieces.Count == 1) primary ??= pieces[0];
        if (primary is { } selected && !pieces.Contains(selected) || pieces.Count > 1 && primary is null)
            return null;
        var chance = fields.Chance(primary.HasValue);
        if (chance is not null)
        {
            var seen = new HashSet<int>();
            foreach (var refund in chance.FailOutputs)
            {
                if (!seen.Add(refund.ItemId) || refund.ItemId == id) return null;
                if (refund.ItemId == primary && refund.Count == 1) continue;
                if (Template(refund.ItemId) is not { IsEquipment: false }) return null;
            }
        }

        var profession = fields.Number("[recipe disjointer level]");
        var knownRequirement = LegacyDisjointerRank(product.ItemId);
        if (profession.HasValue && knownRequirement != 0 && profession.Value != knownRequirement)
            return null;
        var plan = new RecipePlan(costs.ToImmutable(), [product])
        {
            GoldCost = gold,
            Broadcast = fields.Number(BroadcastTypeField) == 1,
            Chance = chance,
            DisjointerLevel = profession ?? knownRequirement,
            // Only the explicit type-0 grammar historically permits deterministic equipment batches.
            SingleAttempt = chance is not null || primary.HasValue || making is not null
                || output.IsEquipment && (fields.Suffix != 0 || fields.Has("[int data]"))
        };

        if (primary is { } source)
            return ChangeEquipment(archive, fields, source, pieces.Count, product.ItemId, making, plan);

        if (fields.HasConversionFlag || fields.Category is not (null or "event")) return null;
        if (making is null) return plan;
        if (!output.IsEquipment || RollReinforcement(archive, output.Path) is not { } roll)
            return null;
        return plan with { ItemMaking = making with { RollReinforcement = roll } };
    }

    private static bool? RollReinforcement(PvfArchive archive, string template)
    {
        // A crafting output can omit [minimum level], required by the unrelated equipment upgrade reader.
        var root = PvfDocument.TryOpen(archive, template, PvfPreamble.Ignore)?.AtRoot().Sections;
        if (root is null
            || root.Where(s => s.Name == "[rarity]").ToArray() is not
                [{ Values: [{ Kind: PvfTokenKind.Int32, Value: >= 0 and <= 6 } rarity] }]
            || root.Where(s => s.Name == "[equipment type]").ToArray() is not [{ Values: var type }]
            || type.Count is < 1 or > 2 || !type[0].IsString
            || type.Count == 2 && type[1] is not { Kind: PvfTokenKind.Int32, Value: >= 0 }
            || !PvfEquipmentSlots.BusinessByName.TryGetValue(archive.ResolveString(type[0].Value), out var slot)
            || slot.Space != BusinessInventorySpace.WornEquipment)
            return null;
        return rarity.Value != (int)DropRarity.Chronicle && slot != PvfEquipmentSlots.BusinessByName["[title name]"];
    }
}
