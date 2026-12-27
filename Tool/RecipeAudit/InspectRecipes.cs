using System.Text.Json;
using System.Text.Encodings.Web;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;

internal static class InspectRecipes
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static async Task RunAsync(string[] args)
    {
        var options = new PvfContentOptions { ChunkCacheBytes = 48 * 1024 * 1024 };
        using var provider = new PvfArchiveProvider(options);
        var archive = provider.Archive;
        var recipes = new PvfRecipeContentSource(provider);
        var jobs = new PvfExpertJobDefinitionSource(provider, options);
        var npc = new NpcProductionRuleService(new PvfNpcProductionContentSource(provider, new PvfNpcShopDefinitionSource(provider)));

        async Task<(string Route, object? External)> Route(int id, RecipeInspection scan)
        {
            if (scan.Plan is not null) return (scan.Plan.MaterialsOnly ? "compound" : "0019", null);
            if (await npc.FindAsync(id, default) is { } service) return ("0019 NPC", service);
            if (await jobs.FindDrawingJobAsync(id, default) is { } job && await jobs.FindAsync(job, default) is { } expert)
            {
                if (expert.Production?.Recipes.GetValueOrDefault(id) is { } item) return ("00EE", new { job, item });
                if (expert.Enchantment?.CardRecipes.GetValueOrDefault(id) is { } card) return ("卡片选材", new { job, card });
            }
            return ("无计划", null);
        }

        if (args is ["--event", var drawing, var source, var level, var roll])
        {
            var eventResult = recipes.PreviewInfiniteUpgrade(int.Parse(drawing), int.Parse(source), int.Parse(level), int.Parse(roll));
            Console.WriteLine(JsonSerializer.Serialize(new { PreviewOnly = true, Result = eventResult }, Json));
            return;
        }
        if (args[0] == "--inspect" && args.Length is 2 or 4)
        {
            int id = int.Parse(args[1]);
            var scan = recipes.Inspect(id);
            var (route, other) = await Route(id, scan);
            object? growth = null;
            var plan = scan.Plan;
            var successCosts = plan?.Required;
            var change = plan?.EquipmentChange;
            var requirement = plan?.ItemMaking ?? (change?.MakingCategory is { } category
                ? new ItemMakingRequirement(category, change.MakingLevel) : null);
            if (requirement is not null && args.Length == 4)
            {
                var table = new PvfItemMakingDefinitionSource(provider).Load();
                var key = ItemMakingRuleService.Category(requirement.Category);
                ItemMakingDecision Bound(bool high) => ItemMakingRuleService.Decide(table, key, requirement.Level,
                    int.Parse(args[2]), int.Parse(args[3]), false, n => high ? n - 1 : 0, change is not null);
                try
                {
                    var low = Bound(false);
                    var high = Bound(true);
                    growth = new { low.Level, low.Bonus, MinGain = low.Change?.Gain ?? 0, MaxGain = high.Change?.Gain ?? 0 };
                    if (low.Bonus.SavedPercent > 0) successCosts = low.Bonus.NetCosts(plan!.Required);
                }
                catch (OpeningRejectedException rejection) when (rejection.LevelShortfall is { })
                {
                    growth = rejection.LevelShortfall;
                    successCosts = null;
                }
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                id, scan.Path, route, other, Diagnostic = route == "无计划" ? scan.Diagnostic : null,
                Raw = Raw(archive, scan.Fields), Growth = growth, Gross = plan?.Required, SuccessCosts = successCosts,
                plan?.GoldCost, plan?.Produced, plan?.Chance, plan?.Broadcast, plan?.SingleAttempt, plan?.DisjointerLevel, requirement,
                Conversion = change is null ? null : new { change.PrimaryItemId, change.RemovesEnchanting, change.RemovesForging,
                    Table = change.Tables is null ? "keep" : change.Tables.Amplification.IsDefaultOrEmpty ? "custom"
                        : change.Tables.Second ? "second" : "first" }
            }, Json));
            return;
        }
        if (args is not ["--fields", var output])
            throw new ArgumentException("--fields new.jsonl | --inspect id [characterLevel points] | --event drawing equipment reinforcement rollPpm");

        using var writer = new StreamWriter(new FileStream(output, FileMode.CreateNew, FileAccess.Write));
        var indexed = new Dictionary<int, int>();
        foreach (var row in archive.ReadList("stackable/stackable.lst").Entries)
            indexed.Add(archive.FindFile("stackable/" + row.RelativePath), row.Id);
        var count = 0;
        var names = new HashSet<string>();
        var shapes = new HashSet<string>();
        for (var i = 0; i < archive.FileCount; i++)
        {
            var entry = archive.GetEntry(i);
            if (!entry.IsScript || !IsDrawing(archive, i)) continue;
            var path = archive.ResolveString(entry.PathOffset) + "/" + archive.ResolveString(entry.NameOffset);
            var fields = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)!.Sections;
            int? id = null;
            string route = "unindexed";
            string? diagnostic = "not in stackable.lst";
            if (indexed.TryGetValue(i, out var index))
            {
                id = index;
                var scan = recipes.Inspect(index);
                route = (await Route(index, scan)).Route;
                diagnostic = route == "无计划" ? scan.Diagnostic : null;
            }
            var keys = fields.Select(s => s.Name).Where(s => !s.StartsWith("[/", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal).ToArray();
            names.UnionWith(keys);
            shapes.Add(string.Join('|', keys));
            writer.WriteLine(JsonSerializer.Serialize(new { id, path, route, diagnostic, Raw = Raw(archive, fields) }, Json));
            count++;
        }
        Console.WriteLine($"scripts={count} fields={names.Count} shapes={shapes.Count}");
    }

    private static bool IsDrawing(PvfArchive archive, int i)
    {
        var reader = archive.OpenScript(i);
        while (reader.Read(out var t))
            if (t.Kind == PvfTokenKind.Identifier && archive.ResolveString(t.Value) == "[stackable type]"
                && reader.Read(out var value) && value.IsString && archive.ResolveString(value.Value) == "[recipe]") return true;
        return false;
    }

    private static object Raw(PvfArchive archive, IReadOnlyList<PvfSection> fields) =>
        fields.Select((f, index) => new
        {
            index, f.Name, Values = f.Values.Select(t => new { Type = t.Kind.ToString(),
                Value = t.IsString ? archive.ResolveString(t.Value) : t.Kind == PvfTokenKind.Single
                    ? t.AsSingle().ToString(System.Globalization.CultureInfo.InvariantCulture) : t.Value.ToString() })
        });
}
