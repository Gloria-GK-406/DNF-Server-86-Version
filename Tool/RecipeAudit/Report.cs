using System.Text;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Server.Data.Inventory;
using static Drawings;

internal sealed class Report(List<Drawing> drawings, Dependencies graph)
{
    private const string KnownHash = "935683FBFED7B19039324ACC8D8948FAC36F64D875018D626D7B921E34096645";
    private static readonly string[] Kinds = ["pool", "shop", "independent", "variant", "world", "quest",
        "eventQuest", "questEnemy", "event", "box", "craft", "equipmentPool", "cera", "ceraSelection", "monster", "secret",
        "npcProduction", "disjoint"];

    private static bool Graded(Drawing r) => r.Level.Length > 0;
    private bool Has(Drawing r, string kind) => graph.Sources[r.Id].Any(s => s.Kind == kind);
    private bool Core(Drawing r) => Has(r, "pool") || Has(r, "shop") || Has(r, "independent");
    private bool Linked(Drawing r) => graph.Depth.ContainsKey(r.Id);
    private bool CompleteInputs(Drawing r) => (r.Inputs.Length > 0 || r.GoldCost > 0) &&
        r.Inputs.All(a => a.Count > 0 && graph.Depth.ContainsKey(a.ItemId));

    public void Write(string output, string hash, SortedDictionary<string, int> scanned, PvfArchive archive)
    {
        Directory.CreateDirectory(output);
        var relevant = new HashSet<int>();
        var queue = new Queue<int>(drawings.Select(d => d.Id)
            .Concat(drawings.SelectMany(d => d.Inputs.Concat(d.Outputs)).Select(a => a.ItemId)));
        while (queue.TryDequeue(out var id))
        {
            if (id <= 0 || !relevant.Add(id)) continue;
            foreach (var a in graph.Sources[id].SelectMany(s => s.Requires)) queue.Enqueue(a.ItemId);
        }

        using (var file = Csv(output, "recipes"))
        {
            Row(file, "id", "name", "type", "itemmaking", "shape", "encoding", "restrictions", "route", "job",
                "settlement", "inputs", "outputs", "sources", "availability", "materials", "missingInputs",
                "issues", "templateWarnings", "verification", "path", "raw");
            foreach (var d in drawings)
            {
                var kinds = string.Join('|', Kinds.Where(k => Has(d, k)));
                var missing = d.Inputs.Where(a => !graph.Depth.ContainsKey(a.ItemId) || a.Count <= 0)
                    .Select(a => a.ItemId <= 0 || a.Count <= 0 ? $"{a.ItemId}=非正值待核" : $"{a.ItemId}={graph.Status(a.ItemId)}");
                Row(file, d.Id, d.Name, d.Type, d.Level, d.Shape, d.Encoding, d.Restrictions, d.Route, d.Job,
                    d.Settlement, Amounts(d.Inputs), Amounts(d.Outputs), kinds,
                    d.Route == "0019 NPC" ? "菜单服务，免持图" : graph.Status(d.Id),
                    d.Inputs.Length == 0 ? (d.GoldCost > 0 ? "仅需金币" : "用料未解析")
                        : CompleteInputs(d) ? "所列材料有候选链" : "缺候选链或数量异常",
                    string.Join('|', missing), d.Issues, d.TemplateWarnings, "获取、存量和结算未验证", d.Path, d.Raw);
            }
        }
        using (var file = Csv(output, "sources"))
        {
            Row(file, "item", "kind", "entry", "conditions", "requires", "excluded", "missing");
            foreach (var id in relevant.Order())
            foreach (var s in graph.Sources[id].OrderBy(s => s.Kind, StringComparer.Ordinal)
                         .ThenBy(s => s.Entry, StringComparer.Ordinal).ThenBy(s => s.Conditions, StringComparer.Ordinal))
                Row(file, id, s.Kind, s.Entry, s.Conditions, Amounts(s.Requires), s.Exclusion,
                    Amounts(s.Requires.Where(a => !graph.Depth.ContainsKey(a.ItemId))));
        }
        var pool = drawings.Where(d => Has(d, "pool")).ToArray();
        var ingredients = pool.SelectMany(d => d.Inputs.Select(a => a.ItemId).Distinct()).ToLookup(id => id);
        var names = new Dictionary<int, string>();
        using (var file = Csv(output, "items"))
        {
            var consumers = drawings.SelectMany(d => d.Inputs.Select(a => a.ItemId).Distinct()
                .Select(id => (Id: id, Drawing: d))).ToLookup(pair => pair.Id, pair => pair.Drawing);
            var stackables = archive.ReadList("stackable/stackable.lst").EntriesById();
            var equipment = archive.ReadList("equipment/equipment.lst").EntriesById();
            Row(file, "item", "availability", "sourceRows", "candidateDepth", "residualCycle", "name", "accountMaterial",
                "drawingCount", "poolDrawingCount", "path");
            foreach (var id in relevant.Order())
            {
                var path = stackables.TryGetValue(id, out var stk) ? "stackable/" + stk.RelativePath :
                    equipment.TryGetValue(id, out var eq) ? "equipment/" + eq.RelativePath : "";
                var name = path == "" ? null : PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.AtRoot()
                    .Sections.FirstOrDefault(s => s.Name == "[name]")?.Values.FirstOrDefault();
                var label = name is { IsString: true } n ? archive.ResolveString(n.Value) : "";
                if (ingredients.Contains(id)) names[id] = label;
                Row(file, id, graph.Status(id), graph.Sources[id].Count(),
                    graph.Depth.TryGetValue(id, out var depth) ? depth.ToString() : "",
                    graph.Cycles.TryGetValue(id, out var cycle) ? cycle.ToString() : "",
                    label, AccountMaterialCatalog.ContainsItem(id),
                    consumers[id].Count(), consumers[id].Count(d => Has(d, "pool")), path);
            }
        }
        var withoutProduction = new Dependencies(graph.Sources.SelectMany(s => s).Where(s => s.Kind != "npcProduction"));
        bool Eligible(Source s) => s.Exclusion == "" && s.Requires.All(a => graph.Depth.ContainsKey(a.ItemId));
        bool Via(int id, string kind) => graph.Sources[id].Any(s => s.Kind == kind && Eligible(s));
        var summary = new StringBuilder();
        summary.AppendLine("# 设计图离线审计").AppendLine().AppendLine($"PVF SHA-256 `{hash}`").AppendLine();
        summary.AppendLine($"已分类 {drawings.Count} 张，含制作等级 {drawings.Count(Graded)} 张。");
        summary.AppendLine($"普通掉落、默认商店和独立掉落并集 {drawings.Count(Core)} 张，" +
            $"其中无计划 {drawings.Count(d => Core(d) && d.Route == "无计划")} 张。");
        summary.AppendLine($"图纸物品来源命中 {drawings.Count(d => graph.Sources.Contains(d.Id))} 张，" +
            $"存在静态候选链 {drawings.Count(Linked)} 张，相关物品中无起点环成员 {relevant.Count(graph.Cycles.ContainsKey)} 个。");
        summary.AppendLine($"另有 NPC 免持图服务 {drawings.Count(d => d.Route == "0019 NPC")} 项，" +
            $"其中 {drawings.Count(d => d.Route == "0019 NPC" && CompleteInputs(d))} 项所需原料有候选链。");
        summary.AppendLine("候选链只检查所列物品依赖。正常可获、有效存量及各自的可完成比例均未知。未执行制作事务或实机验收。");
        summary.AppendLine().AppendLine("|来源（可重叠）|命中图|本来源有候选链|本来源及所列材料有候选链|无计划|有静态疑点或缺口|")
            .AppendLine("|---|---:|---:|---:|---:|---:|");
        foreach (var kind in Kinds)
        {
            var rows = drawings.Where(d => Has(d, kind)).ToList();
            var linked = rows.Where(d => graph.Sources[d.Id].Any(s => s.Kind == kind && s.Exclusion == "" &&
                s.Requires.All(a => graph.Depth.ContainsKey(a.ItemId)))).ToList();
            summary.AppendLine($"|{kind}|{rows.Count}|{linked.Count}|{linked.Count(CompleteInputs)}|{rows.Count(d => d.Route == "无计划")}|{rows.Count(d => d.Issues != "")}|");
        }
        summary.AppendLine().AppendLine("|制作路径|张数|图有候选链|图和所列材料都有候选链|有静态疑点或缺口|")
            .AppendLine("|---|---:|---:|---:|---:|");
        foreach (var group in drawings.GroupBy(d => d.Route))
            summary.AppendLine($"|{group.Key}|{group.Count()}|{group.Count(Linked)}|{group.Count(d => Linked(d) && CompleteInputs(d))}|{group.Count(d => d.Issues != "")}|");
        summary.AppendLine().AppendLine($"独立装备模板告警 {drawings.Count(d => d.TemplateWarnings != "")} 张，不单凭此判定结算失败。");
        summary.AppendLine().AppendLine("|结构|无制作等级|有制作等级|").AppendLine("|---|---:|---:|");
        foreach (var g in drawings.GroupBy(d => d.Shape))
            summary.AppendLine($"|{g.Key}|{g.Count(d => !Graded(d))}|{g.Count(Graded)}|");
        summary.AppendLine().AppendLine("## 普通掉落图纸的材料").AppendLine();
        summary.AppendLine($"共 {ingredients.Count} 种材料，{pool.Count(CompleteInputs)} 张图所列材料有候选链。" +
            $"去掉 NPC 加工后，{ingredients.Count(g => !withoutProduction.Depth.ContainsKey(g.Key))} 种材料缺链，" +
            $"{pool.Count(d => CompleteInputs(d) && d.Inputs.All(a => withoutProduction.Depth.ContainsKey(a.ItemId)))} 张图所列材料仍有候选链。");
        summary.AppendLine().AppendLine("|材料|涉及图纸|有候选链的入口|排除 NPC 加工后|加工单、单位原料和费用|")
            .AppendLine("|---|---:|---|---|---|");
        foreach (var g in ingredients.OrderBy(g => g.Key))
        {
            var kinds = string.Join(", ", graph.Sources[g.Key].Where(Eligible).GroupBy(s => s.Kind)
                .OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}×{k.Count()}"));
            var recipes = string.Join(", ", graph.Sources[g.Key].Where(s => s.Kind == "npcProduction" && Eligible(s))
                .Select(s => $"{s.Entry} {Amounts(s.Requires)} {s.Conditions}"));
            summary.AppendLine($"|{g.Key} {names.GetValueOrDefault(g.Key)}|{g.Count()}|{kinds}|{withoutProduction.Status(g.Key)}|{recipes}|");
        }
        summary.AppendLine().AppendLine("## 内容扫描量").AppendLine();
        foreach (var (key, value) in scanned) summary.AppendLine($"- {key} {value}");
        File.WriteAllText(Path.Combine(output, "summary.md"), summary.ToString());
        Console.WriteLine(summary);

        if (drawings.Count == 0 || drawings.Select(d => d.Id).Distinct().Count() != drawings.Count)
            throw new InvalidDataException("Empty or duplicate drawing census.");
        if (hash == KnownHash && (drawings.Count != 9268 || drawings.Count(Graded) != 7579 ||
            drawings.Count(d => Graded(d) && d.Shape == "单件装备候选") != 6899 ||
            drawings.Count(d => Has(d, "pool")) != 760 || drawings.Count(d => Has(d, "shop")) != 208 ||
            drawings.Count(d => Has(d, "independent")) != 7 || drawings.Count(Core) != 975 ||
            drawings.Count(d => Has(d, "secret")) != 503 ||
            drawings.Count(d => d.Route == "0019 NPC" && d.Issues == "") != 31 ||
            ingredients.Count(g => Via(g.Key, "npcProduction")) != 17 ||
            ingredients.Count != 27 || pool.Count(CompleteInputs) != 760 ||
            !Via(3037, "disjoint") || !Via(3166, "disjoint") || !Via(3166, "secret") ||
            !Via(3153, "npcProduction") || !Via(3174, "npcProduction") || !Via(3135, "npcProduction") ||
            drawings.Count(d => Has(d, "pool") && Graded(d) && d.Shape == "单件装备候选") != 760 ||
            drawings.Count(d => d.Id is 2654516 or 2655005 && d.Shape == "零值或负值") != 2 ||
            drawings.Count(d => d.Id is 5384 or 5385 && d.Shape == "特殊产出") != 2))
            throw new InvalidDataException("0.4.2 census differs from #175 reference. Inspect the output.");
    }

    private static StreamWriter Csv(string path, string name) =>
        new(Path.Combine(path, name + ".csv"), false, new UTF8Encoding(true));

    private static void Row(StreamWriter file, params object[] values) =>
        file.WriteLine(string.Join(",", values.Select(value => "\"" + value.ToString()!.Replace("\"", "\"\"") + "\"")));
}
