using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;

internal sealed record Drawing(int Id, string Path, string Name, string Type, string Level, string Shape,
    string Encoding, string Restrictions, string Route, string Job, string Settlement,
    RecipeAmount[] Inputs, RecipeAmount[] Outputs, string Issues, string TemplateWarnings, string Raw, int GoldCost);

internal sealed class Drawings(PvfArchiveProvider provider, PvfContentOptions options,
    PvfItemPlacementDefinitionSource placements, PvfPackageOpeningDefinitionSource packages)
{
    private readonly PvfRecipeContentSource recipes = new(provider);
    private readonly NpcProductionRuleService npcProduction =
        new(new PvfNpcProductionContentSource(provider, new PvfNpcShopDefinitionSource(provider)));
    private readonly PvfExpertJobDefinitionSource jobs = new(provider, options);
    private readonly PvfItemUseRuleDefinitionSource uses = new(provider);
    private readonly PvfEquipmentDefinitionSource equipment = new(provider);
    private readonly PvfArchive archive = provider.Archive;
    private readonly HashSet<int> equipmentIds = provider.Archive.ReadList("equipment/equipment.lst")
        .Entries.Select(x => x.Id).ToHashSet();

    public async Task<List<Drawing>> ReadAsync(IReadOnlyDictionary<int, (int Id, string RelativePath)> stackables,
        List<Source> sources)
    {
        var drawings = new List<Drawing>();
        foreach (var (id, relative) in stackables.Values.OrderBy(x => x.Id))
        {
            var path = "stackable/" + relative;
            var sections = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.AtRoot().Sections;
            if (sections is null || !sections.Any(s => s.Name == "[stackable type]" &&
                    s.Values.Any(t => t.IsString && archive.ResolveString(t.Value) == "[recipe]"))) continue;
            var fields = sections.ToLookup(s => s.Name);
            string Text(string key) => string.Join(' ', fields[key].SelectMany(s => s.Values)
                .Select(t => t.IsString ? archive.ResolveString(t.Value) : t.Value.ToString())).Trim();
            var type = Text("[stackable type]");
            var level = Text("[minimum itemmaking level]");
            var category = Text("[item category]");
            var skill = Text("[need skill]");
            var decoded = Decode(fields);
            var npc = await npcProduction.FindAsync(id, default);
            var plan = await recipes.GetAsync(id, default);
            var shape = npc is null ? Shape() : "NPC 加工";
            string Shape()
            {
                if (fields.Contains("[maintain ability]"))
                    return fields.Contains("[success rate]") ? "概率继承" : category == "event" ? "活动升级" : "属性继承";
                if (category == "use 2nd upgrade table" || fields.Contains("[use 2nd upgrade table]")) return "第二升级表";
                if (plan?.EquipmentChange?.Tables is { } tables) return tables.Second ? "第二升级表" : "装备调整表";
                if (skill != "") return decoded.Outputs.Length != 0 ? "技能显式产出"
                    : type == "[recipe] 0" ? "技能选材" : "技能无产出";
                if (decoded.Error != "") return decoded.Error;
                if (decoded.Inputs.Any(a => a.ItemId < 0 || a.Count <= 0)
                    || decoded.Outputs.Any(a => a.ItemId <= 0 || a.Count <= 0)) return "零值或负值";
                if (decoded.Inputs.Any(a => a.ItemId == 0))
                    return decoded.Inputs.All(a => a.ItemId == 0) ? "纯金币" : "材料与金币";
                if (decoded.Inputs.Any(a => !stackables.ContainsKey(a.ItemId))) return "非堆叠索引输入";
                if (decoded.Outputs is [{ Count: 1 } output] && equipmentIds.Contains(output.ItemId)) return "单件装备候选";
                if (decoded.Outputs.All(a => stackables.ContainsKey(a.ItemId))) return "堆叠产出";
                return "特殊产出";
            }

            var job = await jobs.FindDrawingJobAsync(id, default);
            var expert = job is { } j ? await jobs.FindAsync(j, default) : null;
            var production = expert?.Production?.Recipes.GetValueOrDefault(id);
            var card = expert?.Enchantment?.CardRecipes.GetValueOrDefault(id);
            var route = npc is not null ? "0019 NPC" : plan is not null ? "0019" : production is not null ? "00EE" :
                card is not null ? "卡片选材" : job is not null ? "仅职业目录" : "无计划";
            RecipeAmount[] inputs = npc is not null ? [npc.Material] : plan is not null ? [.. plan.Required] :
                (production?.Materials ?? card?.Materials)?.ToArray() ?? decoded.Inputs;
            RecipeAmount[] outputs = npc is not null ? [new(npc.ProductId, 1)] : plan is not null ? [.. plan.Produced] :
                production is not null ? [production.Product] : decoded.Outputs;
            var settlement = npc is not null ? $"npc={npc.NpcId} menu={npc.MenuId} gold={npc.Gold} mode=1"
                : plan?.Chance is { } chance
                ? $"chance={chance.SuccessPerTenThousand}/10000 maintain={chance.MaintainAbility} fail={Amounts(chance.FailOutputs)}"
                : plan?.EquipmentChange is { } change
                    ? $"table={change.Tables?.Second switch { true => 2, false => 1, null => 0 }} removeForging={change.RemovesForging} making={change.MakingCategory}/{change.MakingLevel}"
                : plan?.ItemMaking is { } making
                    ? $"making={making.Category}/{making.Level} reinforcement={making.RollReinforcement} single={plan.SingleAttempt} disjointer={plan.DisjointerLevel} broadcast={plan.Broadcast}"
                : plan is not null ? $"single={plan.SingleAttempt} disjointer={plan.DisjointerLevel} broadcast={plan.Broadcast}"
                : production is not null ? $"level={production.RequiredLevel} gold={production.GoldCost}"
                : card is not null ? $"level={card.RequiredLevel} cardOptions={card.BeadsByCardId.Count} beadCosts={Amounts(card.BeadMaterials)}" : "";
            if (plan is { GoldCost: > 0 }) settlement += $" gold={plan.GoldCost}";
            if (route == "无计划" && inputs.Any(x => x.ItemId == 0 && x.Count > 0))
            {
                settlement = $"declaredGold={inputs.Where(x => x.ItemId == 0 && x.Count > 0).Sum(x => (long)x.Count)}";
                inputs = inputs.Where(x => x.ItemId != 0 || x.Count <= 0).ToArray();
            }
            var use = await uses.GetAsync(id, default);
            var restrictions = $"level={use?.MinimumLevel}-{use?.MaximumLevel} jobs={Text("[usable job]")} " +
                $"place={Text("[action usable place]")} skill={skill} category={category} impossible={Text("[impossible contents]")}";
            var issues = new List<string>();
            if (npc is null && plan is null && production is null && card is null)
                issues.Add(skill != "" ? "缺职业生产或专用规则" : $"内容源无计划/{shape}");
            if (plan is not null && job is not null || npc is not null && (plan is not null || job is not null))
                issues.Add("入口重叠");
            if (card is not null) issues.Add("需另选卡片和目标");
            if (use is not { IsReadable: true }) issues.Add("使用条件不可读");
            if (await placements.GetAsync(id, default) is null) issues.Add("图纸无位置");
            if (decoded.Error != "" && card is null && plan is null && production is null) issues.Add(decoded.Error);
            if (inputs.Any(a => a.ItemId <= 0 || a.Count <= 0)) issues.Add("材料含非正值");
            foreach (var a in inputs.Where(a => a.ItemId > 0))
            {
                var p = await placements.GetAsync(a.ItemId, default);
                if (p is null) issues.Add($"材料无位置/{a.ItemId}");
                else if (plan is { Chance: null, EquipmentChange: null } && p.WorldClass != ItemWorldClass.Interchangeable
                    && !fields.Contains("[maintain ability]") && category != "use 2nd upgrade table")
                    issues.Add($"特殊实例输入/{a.ItemId}/{p.WorldClass}");
            }
            var warnings = new List<string>();
            foreach (var a in outputs.Where(a => a.ItemId > 0))
            {
                var reward = await packages.GetRewardAsync(a.ItemId, default);
                if (reward is not { Supported: true }) issues.Add($"产物定义缺失或不支持/{a.ItemId}");
                else if (reward.Placement.WorldClass == ItemWorldClass.Equipment)
                {
                    try
                    {
                        if (await equipment.GetEquipmentAsync(a.ItemId, default) is null)
                            warnings.Add($"装备模板缺失/{a.ItemId}");
                    }
                    catch (InvalidDataException ex) { warnings.Add($"装备模板异常/{a.ItemId}/{ex.Message}"); }
                }
                else if (plan is not null && (reward.Placement.WorldClass != ItemWorldClass.Interchangeable ||
                    reward.Placement.Destination.Space is BusinessInventorySpace.SharedMaterial or BusinessInventorySpace.VirtualResource))
                    issues.Add($"特殊产物/{a.ItemId}");
            }
            var problems = string.Join('|', issues.Distinct());
            var raw = string.Join(' ', sections.Where(s => s.Name is "[input item]" or "[output item]" or "[int data]"
                    or "[success rate]" or "[fail output]" or "[maintain ability]" or "[custom upgrade type]" or "[action type]")
                .Select(s => s.Name).Distinct().Select(k => k + Text(k)));
            drawings.Add(new(id, path, Text("[name]"), type, level, shape, decoded.Encoding, restrictions,
                route, job?.ToString() ?? "", settlement, inputs, outputs, problems, string.Join('|', warnings), raw, plan?.GoldCost ?? 0));
            if (npc is not null)
                sources.Add(new(npc.ProductId, "npcProduction", $"{npc.NpcId}/{npc.MenuId}/{id}",
                    $"gold={npc.Gold} count=1", inputs, problems));
            else if (plan is not null || production is not null)
                foreach (var product in outputs)
                    sources.Add(new(product.ItemId, "craft", id.ToString(), $"{route} count={product.Count} {settlement}",
                        [new(id, 1), .. inputs], problems));
        }
        return drawings;
    }

    internal static string Amounts(IEnumerable<RecipeAmount> amounts) =>
        string.Join('|', amounts.Select(a => $"{a.ItemId}*{a.Count}"));

    private sealed record Decoded(string Encoding, RecipeAmount[] Inputs, RecipeAmount[] Outputs, string Error = "");

    private static Decoded Decode(ILookup<string, PvfSection> fields)
    {
        int[]? Values(string tag) => fields[tag].ToArray() is [var section]
            && section.Values.All(t => t.Kind == PvfTokenKind.Int32) ? section.Values.Select(t => t.Value).ToArray() : null;
        static RecipeAmount[] Pairs(int[]? values) => values is not null && values.Length % 2 == 0
            ? values.Chunk(2).Select(p => new RecipeAmount(p[0], p[1])).ToArray() : [];
        var data = Values("[int data]");
        if (fields.Contains("[input item]") || fields.Contains("[output item]"))
        {
            var input = Pairs(Values("[input item]"));
            var output = Pairs(Values("[output item]"));
            var mixed = fields.Contains("[int data]") && data is not [2];
            return new(data is [2] ? "显式+2" : mixed ? "混合" : "显式", input, output,
                mixed ? "混合编码" : input.Length == 0 || output.Length == 0 ? "缺完整输入或输出" : "");
        }
        if (data is not [>= 1 and <= 64, ..] || data.Length != data[0] * 2 + 5 || data[^4] != 1 || data[^1] != 0)
            return new(fields.Contains("[int data]") ? "整数" : "缺表", [], [], "缺表或异常编码");
        return new("整数", Pairs(data[1..^4]), Pairs(data[^3..^1]));
    }
}
