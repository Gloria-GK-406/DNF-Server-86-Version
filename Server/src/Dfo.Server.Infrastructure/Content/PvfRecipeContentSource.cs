using Dfo.Pvf.Schema;
using Dfo.Pvf;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;
using System.Collections.Immutable;

namespace Dfo.Server.Infrastructure.Content;

internal sealed partial class PvfRecipeContentSource(PvfArchiveProvider provider) : IRecipeContentSource, Dfo.Server.Abstractions.Content.IContentWarmup
{
    private static class Fields
    {
        internal static readonly PvfField<IReadOnlyList<int>> InputItemField = PvfField.Int32List("[input item]", optional: true);
        internal static readonly PvfField<IReadOnlyList<int>> OutputItemField = PvfField.Int32List("[output item]", optional: true);

        internal static readonly PvfField<IReadOnlyList<PvfToken>> StackableTypeField = PvfField.Tokens("[stackable type]", optional: true);
        internal static readonly PvfField<IReadOnlyList<PvfToken>> NeedSkillField = PvfField.Tokens("[need skill]", optional: true);
        internal static readonly PvfField<IReadOnlyList<PvfToken>> ItemMakingField = PvfField.Tokens("[minimum itemmaking level]", optional: true);
        internal static readonly PvfField<int> RarityField = PvfField.Int32("[rarity]");
        internal static readonly PvfField<IReadOnlyList<PvfToken>> EquipmentTypeField = PvfField.Tokens("[equipment type]");
        internal static readonly PvfField<IReadOnlyList<int>> IntDataField = PvfField.Int32List("[int data]", optional: true);
        internal static readonly PvfField<IReadOnlyList<PvfToken>> SuccessRateField = PvfField.Tokens("[success rate]", optional: true);
        internal static readonly PvfField<IReadOnlyList<PvfToken>> FailureItemField = PvfField.Tokens("[failure item]", optional: true);
        internal static readonly PvfField<IReadOnlyList<PvfToken>> FailItemField = PvfField.Tokens("[fail item]", optional: true);
    }

    internal const string FailOutputField = "[fail output]";
    internal const string MaintainAbilityField = "[maintain ability]";
    internal const string BroadcastTypeField = "[broadcast type]";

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
            var archive = provider.Archive;
            PathsIndex(archive);
            equipment ??= PvfListFile.Paths(archive, "equipment/equipment.lst", prefix: "equipment/");
            return ValueTask.FromResult(paths.Count);
        }
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(paths))]
    private void PathsIndex(Dfo.Pvf.PvfArchive archive)
    {
        paths ??= PvfListFile.Paths(archive, "stackable/stackable.lst");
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
        if (!paths.TryGetValue(id, out var path)) return null;
        // The activity's source item points at the result, whose reciprocal declaration owns the cost.
        if (id is 490001020 or 490001021) return ReadMaterialCompound(archive, 490001020, 490001021);
        if (id is JewelryBattleView.FragmentItemId or 490003590)
            return ReadMaterialCompound(archive, JewelryBattleView.FragmentItemId, 490003590);
        var sections = (PvfDocument.TryOpen(archive, "stackable/" + path, PvfPreamble.Ignore)?.Sections ?? []);
        var type = sections.SingleOrDefault(s => s.Name == Fields.StackableTypeField.Name);
        if (type is null || type.Values.Count != 2 || !type.Values[0].IsString
            || archive.ResolveString(type.Values[0].Value) != "[recipe]"
            || type.Values[1].Kind != PvfTokenKind.Int32 || type.Values[1].Value is not (0 or 1)) return null;
        if (type.Values[1].Value == 1 && !sections.Any(s => s.Name == Fields.SuccessRateField.Name)
            && (IsLegacyArmorDrawing(id) || sections.Any(s => s.Name is MaintainAbilityField or "[use 2nd upgrade table]"
                || s.Name == Fields.InputItemField.Name && s.Values.Where((_, index) => index % 2 == 0)
                    .Any(t => !paths.ContainsKey(t.Value)))))
            return ReadEquipmentChange(id, archive, sections, paths, Rows(Fields.InputItemField.Name), Rows(Fields.OutputItemField.Name));
        // Professional and conditional recipes require their own semantics; never silently grant success.
        if (sections.Any(s => s.Name == Fields.FailureItemField.Name || s.Name == Fields.FailItemField.Name
            || s.Name == "[expertjob only]"
            || s.Name == Fields.NeedSkillField.Name && s.Values.Count != 0)) return null;
        var encoded = sections.Where(s => s.Name == Fields.IntDataField.Name).ToArray();
        var ordinary = sections.All(s => s.Name is not (FailOutputField or MaintainAbilityField
            or "[success rate]" or "[use 2nd upgrade table]" or "[custom upgrade type]" or "[action type]"));
        ItemMakingRequirement? itemMaking = null;
        var making = sections.Where(s => s.Name == Fields.ItemMakingField.Name).ToArray();
        if (making.Length != 0)
        {
            // A21 also marks some transformations with a difficulty. Never send them to either
            // ordinary crafting or the requiem branch. The second upgrade table is an item category.
            if (!ordinary || type.Values[1].Value != 1 || sections.Any(s => s.Name == "[item category]")
                || making is not [{ Values: [{ IsString: true } category, { Kind: PvfTokenKind.Int32, Value: >= 1 and <= 8 } level] }])
                return null;
            var name = archive.ResolveString(category.Value);
            if (name is not ("weapon" or "cloth" or "leather" or "larmor" or "harmor" or "plate"
                or "amulet" or "wrist" or "ring" or "support" or "magic stone")) return null;
            itemMaking = new(name, level.Value);
        }
        if (encoded.Length != 0)
        {
            if (!ordinary || encoded.Length != 1 || sections.Any(s => s.Name is "[input item]" or "[output item]" or "[item category]"))
                return null;
            return Decode(encoded[0].Values);
        }
        var input = Rows(Fields.InputItemField.Name); var output = Rows(Fields.OutputItemField.Name);
        if (input.IsDefaultOrEmpty || output.IsDefaultOrEmpty) return null;
        var rate = sections.Where(s => s.Name == Fields.SuccessRateField.Name).ToArray();
        // Every A21 drawing that declares it gives 1; the client's wording for it is "crafted with a drawing".
        var broadcast = sections.Any(s => s.Name == BroadcastTypeField
            && s.Values is [{ Kind: PvfTokenKind.Int32, Value: not 0 }]);
        if (ordinary)
        {
            if (type.Values[1].Value == 0) return new(input, output) { Broadcast = broadcast };
            if (sections.Any(s => s.Name == "[item category]")) return null;
            return Ordinary(input, output);
        }
        if (type.Values[1].Value != 1) return null;
        var fail = Rows(FailOutputField);
        var maintain = sections.Where(s => s.Name == MaintainAbilityField).ToArray();
        if (rate is not [{ Values: [{ Kind: PvfTokenKind.Int32 } chance] }] || chance.Value is < 0 or > 10000
            || fail.IsDefaultOrEmpty
            || maintain is not [{ Values: [{ IsString: true } mode] }] || archive.ResolveString(mode.Value) != "normal")
            return null;
        return new(input, output) { Chance = new(chance.Value, fail, MaintainAbility: true), Broadcast = broadcast };
        RecipePlan? Ordinary(ImmutableArray<RecipeAmount> costs, ImmutableArray<RecipeAmount> products)
        {
            // Equipment inputs can transfer or adjust attributes. They need a separate settlement.
            if (costs.Any(x => !paths.ContainsKey(x.ItemId)) || products is not [{ Count: > 0 }]
                || products[0].Count != 1 && !paths.ContainsKey(products[0].ItemId)) return null;
            var makingRequirement = itemMaking;
            if (makingRequirement is not null)
            {
                equipment ??= PvfListFile.Paths(archive, "equipment/equipment.lst", prefix: "equipment/");
                if (products[0].Count != 1 || paths.ContainsKey(products[0].ItemId)
                    || !equipment.TryGetValue(products[0].ItemId, out var template) || costs.Any(x => equipment.ContainsKey(x.ItemId))
                    || RollReinforcement(archive, template) is not { } roll)
                    return null;
                makingRequirement = makingRequirement with { RollReinforcement = roll };
            }
            return new(costs, products)
            {
                ItemMaking = makingRequirement,
                // The A21 descriptions specify a disassembler level in addition to other requirements.
                DisjointerLevel = id switch { 9404 => 5, 9405 => 9, _ => 0 },
                SingleAttempt = !paths.ContainsKey(products[0].ItemId),
            };
        }

        RecipePlan? Decode(IReadOnlyList<PvfToken> values)
        {
            // A21: N positive material pairs, one product pair, then zero skill rows.
            // A nonzero tail (e.g. 10002594) is conditional, never a plain drawing.
            if (values.Count is < 7 or > 133 || values.Any(t => t.Kind != PvfTokenKind.Int32)
                || values[0].Value is < 1 or > 64 || values.Count != 2 * values[0].Value + 5
                || values[^4].Value != 1 || values[^3].Value <= 0 || values[^2].Value <= 0 || values[^1].Value != 0)
                return null;
            var costs = ImmutableArray.CreateBuilder<RecipeAmount>(values[0].Value);
            for (var i = 1; i < values.Count - 4; i += 2)
            {
                if (values[i].Value <= 0 || values[i + 1].Value <= 0) return null;
                costs.Add(new(values[i].Value, values[i + 1].Value));
            }
            return Ordinary(costs.MoveToImmutable(), [new(values[^3].Value, values[^2].Value)]);
        }

        ImmutableArray<RecipeAmount> Rows(string tag)
        {
            var rows = sections.Where(s => s.Name == tag).ToArray();
            if (rows.Length != 1 || rows[0].Values.Count is 0 or > 128 || rows[0].Values.Count % 2 != 0
                || rows[0].Values.Any(t => t.Kind != PvfTokenKind.Int32 || t.Value <= 0)) return [];
            return rows[0].Values.Chunk(2).Select(pair => new RecipeAmount(pair[0].Value, pair[1].Value)).ToImmutableArray();
        }
    }

    private static bool? RollReinforcement(PvfArchive archive, string template)
    {
        // The output owns the rarity and slot. Chronicle templates such as 510013 can omit
        // [minimum level], which is required by the general equipment upgrade reader.
        var root = PvfDocument.TryOpen(archive, template, PvfPreamble.Ignore)?.AtRoot().Sections;
        if (root is null
            || root.Where(s => s.Name == Fields.RarityField.Name).ToArray() is not
                [{ Values: [{ Kind: PvfTokenKind.Int32, Value: >= 0 and <= 6 } rarity] }]
            || root.Where(s => s.Name == Fields.EquipmentTypeField.Name).ToArray() is not [{ Values: var type }]
            || type.Count is < 1 or > 2 || !type[0].IsString
            || type.Count == 2 && type[1] is not { Kind: PvfTokenKind.Int32, Value: >= 0 }
            || !PvfEquipmentSlots.BusinessByName.TryGetValue(archive.ResolveString(type[0].Value), out var slot)
            || slot.Space != BusinessInventorySpace.WornEquipment)
            return null;
        // The 70 reference excludes Chronicle pieces and titles. Both A21 title names share a slot.
        return rarity.Value != (int)DropRarity.Chronicle && slot != PvfEquipmentSlots.BusinessByName["[title name]"];
    }

    private RecipePlan? ReadMaterialCompound(PvfArchive archive, int materialId, int productId)
    {
        if (paths is null || !paths.TryGetValue(materialId, out var materialPath) || !paths.TryGetValue(productId, out var productPath))
            return null;
        var source = PvfDocument.TryOpen(archive, "stackable/" + materialPath, PvfPreamble.Ignore)?.AtRoot();
        if (source?.Sections.SingleOrDefault(section => section.Name == "[action type]")?.Values
            is not [{ IsString: true } action, { Kind: PvfTokenKind.Int32 } target] || target.Value != productId
            || archive.ResolveString(action.Value) != "[compound item]") return null;
        var sections = PvfDocument.TryOpen(archive, "stackable/" + productPath, PvfPreamble.Ignore)?.Sections ?? [];
        var block = sections.SingleOrDefault(section => section.Name == "[compound need material info]");
        if (block is null) return null;
        var cost = sections.SkipWhile(section => section != block).Take(5).ToArray();
        return cost is
        [
            { Values.Count: 0 },
            { Name: "[material count]", Values: [{ Kind: PvfTokenKind.Int32, Value: 1 }] },
            { Name: "[materials]", Values: [{ Kind: PvfTokenKind.Int32 } material,
                { Kind: PvfTokenKind.Int32, Value: > 0 and var count }] },
            { Name: "[/materials]" },
            { Name: "[/compound need material info]" },
        ] && material.Value == materialId ? new([new(materialId, count)], [new(productId, 1)]) { MaterialsOnly = true } : null;
    }
}
