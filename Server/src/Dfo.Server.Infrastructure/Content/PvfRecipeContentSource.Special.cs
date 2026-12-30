using System.Collections.Immutable;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Inventory;

namespace Dfo.Server.Infrastructure.Content;

internal sealed partial class PvfRecipeContentSource
{
    private readonly Dictionary<int, RecipePlan?> compoundProducts = [];

    public ValueTask<RecipePlan?> GetByProductAsync(int productId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var archive = provider.Archive;
            PathsIndex(archive);
            return ValueTask.FromResult(CompoundProduct(archive, productId));
        }
    }

    // An intermediate product can also point at the next stage. A source-slot request follows
    // its action. A product request must never follow that action or recursively craft inputs.
    private RecipePlan? ReadLinkedCompound(PvfArchive archive, int id)
    {
        var source = CompoundScript(archive, id, paths, equipment);
        if (source is null || !CompoundTarget(archive, source, out var target)) return null;
        if (target == 0 || target == id) return CompoundProduct(archive, id);
        var plan = CompoundProduct(archive, target);
        return plan is not null && plan.Required.Any(r => r.ItemId == id) ? plan : null;
    }

    private RecipePlan? CompoundProduct(PvfArchive archive, int id)
    {
        if (paths is null || !paths.ContainsKey(id)) return null;
        if (!compoundProducts.TryGetValue(id, out var result))
            compoundProducts[id] = result = ReadCompoundProduct(archive, id, paths, equipment);
        return result;
    }

    // Activity rewards and 0x0204 must follow the very same validated links as crafting itself.
    internal static RecipePlan? ReadCompoundProduct(PvfArchive archive, int id,
        IReadOnlyDictionary<int, string> paths, IReadOnlyDictionary<int, string>? equipment)
    {
        const string open = "[compound need material info]";
        const string close = "[/compound need material info]";
        var product = CompoundScript(archive, id, paths, equipment);
        if (product is null || product.AtRoot().Sections.Count(s => s.Name == open) != 1) return null;
        var sections = product.Sections;
        if (sections.Count(s => s.Name == open) != 1 || sections.Count(s => s.Name == close) != 1
            || sections.SkipWhile(s => s.Name != open).Take(5).ToArray() is not
            [
                { Values.Count: 0 },
                { Name: "[material count]", Values: [{ Kind: PvfTokenKind.Int32, Value: >= 1 and <= 64 } count] },
                { Name: "[materials]", Values: var materials },
                { Name: "[/materials]", Values.Count: 0 },
                { Name: close, Values.Count: 0 }
            ]
            // -1 and "choose N of M" are distinct forms without a verified selection contract.
            || materials.Count != count.Value * 2
            || materials.Any(t => t.Kind != PvfTokenKind.Int32 || t.Value <= 0)) return null;

        var costs = ImmutableArray.CreateBuilder<RecipeAmount>(count.Value);
        var ids = new HashSet<int>();
        var hasEntry = false;
        for (var i = 0; i < materials.Count; i += 2)
        {
            var item = materials[i].Value;
            if (item == id || !ids.Add(item)) return null;
            var source = CompoundScript(archive, item, paths, equipment);
            if (source is null || !CompoundTarget(archive, source, out var target)) return null;
            if (target != 0)
            {
                if (target != id || !UnrestrictedCompoundEntry(archive, source)) return null;
                hasEntry = true;
            }
            costs.Add(new(item, materials[i + 1].Value));
        }
        // A passive ingredient (e.g. the box in a box + timer recipe) need not have an action.
        return hasEntry ? new(costs.MoveToImmutable(), [new(id, 1)]) { MaterialsOnly = true } : null;
    }

    private static PvfDocument? CompoundScript(PvfArchive archive, int id,
        IReadOnlyDictionary<int, string>? paths, IReadOnlyDictionary<int, string>? equipment)
    {
        if (paths is null || !paths.TryGetValue(id, out var path) || equipment?.ContainsKey(id) == true) return null;
        var script = PvfDocument.TryOpen(archive, "stackable/" + path, PvfPreamble.Ignore);
        if (script is null) return null;
        var root = script.AtRoot().Sections;
        if (root.Where(s => s.Name == "[stackable type]").ToArray() is not
            [{ Values: [{ IsString: true } kind, { Kind: PvfTokenKind.Int32, Value: 0 }] }]
            || archive.ResolveString(kind.Value) is not ("[waste]" or "[material]" or "[etc]" or "[booster]" or "[expert town potion]")
            || root.Any(s => s.Name.StartsWith("[recipe ", StringComparison.Ordinal)
                || s.Name is "[input item]" or "[output item]" or "[need skill]" or "[expertjob only]"
                    or "[success rate]" or "[fail output]" or "[minimum itemmaking level]" or "[maintain ability]"
                    or "[custom upgrade type]" or "[use 2nd upgrade table]" or "[broadcast type]"))
            return null;
        return script;
    }

    private static bool CompoundTarget(PvfArchive archive, PvfDocument script, out int target)
    {
        target = 0;
        var actions = script.AtRoot().Sections.Where(s => s.Name == "[action type]").ToArray();
        if (actions.Length == 0) return true;
        if (actions is not [{ Values: [{ IsString: true } action, { Kind: PvfTokenKind.Int32, Value: > 0 } id] }]
            || archive.ResolveString(action.Value) != "[compound item]") return false;
        target = id.Value;
        return true;
    }

    // Product mode does not own a selected source slot. Only accept entries whose use has
    // no additional character, location, event, skill or cooldown requirements.
    private static bool UnrestrictedCompoundEntry(PvfArchive archive, PvfDocument script)
    {
        foreach (var field in script.AtRoot().Sections)
        {
            switch (field.Name)
            {
                case "[usable job]" when field.Values is [{ IsString: true } job] && archive.ResolveString(job.Value) == "[all]":
                case "[minimum level]" when field.Values is [{ Kind: PvfTokenKind.Int32, Value: 1 }]:
                case "[impossible contents]" when field.Values.All(t => t.IsString && archive.ResolveString(t.Value) is "ban redeemitem" or "gift"):
                case "[stackable type]" or "[action type]" or "[compound need material info]" or "[name]" or "[name2]"
                    or "[explain]" or "[flavor text]" or "[grade]" or "[rarity]" or "[attach type]" or "[weight]"
                    or "[price]" or "[value]" or "[icon]" or "[icon mark]" or "[field image]" or "[move wav]"
                    or "[item category]" or "[stack limit]" or "[daily delete item]":
                    break;
                default: return false;
            }
        }
        return true;
    }
}
