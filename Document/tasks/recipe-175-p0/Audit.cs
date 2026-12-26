using System.Security.Cryptography;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;

// 仅普查锁定的 0.4.2 内容。结构候选不等于可执行计划。
var path = args.FirstOrDefault(x => x != "--all") ?? "E:/Project/DNF/ClientStore/versions/content/0.4.2/Script.pvf";
using (var file = File.OpenRead(path))
    if (Convert.ToHexString(SHA256.HashData(file)) != "935683FBFED7B19039324ACC8D8948FAC36F64D875018D626D7B921E34096645")
        throw new InvalidDataException("需要 content 0.4.2 Script.pvf");
using var archive = PvfArchive.Open(path);
string Value(PvfToken t) => t.IsString ? archive.ResolveString(t.Value) : t.Value.ToString();
foreach (var s in PvfDocument.Open(archive, "etc/itemmakingskill.etc").Sections)
    if (s.Values.Count > 0) Console.WriteLine($"{s.Name} {string.Join(' ', s.Values.Select(Value))}");

var stacks = archive.ReadList("stackable/stackable.lst").EntriesById();
var equips = archive.ReadList("equipment/equipment.lst").EntriesById();
var counts = new SortedDictionary<string, int>();
void Count(string key) => counts[key] = counts.GetValueOrDefault(key) + 1;
foreach (var (id, name) in stacks.Values.OrderBy(x => x.Id))
{
    var root = PvfDocument.TryOpen(archive, "stackable/" + name, PvfPreamble.Ignore)?.AtRoot().Sections;
    if (root is null) continue;
    string[] Get(string key) => root.Where(s => s.Name == key).SelectMany(s => s.Values).Select(Value).ToArray();
    if (!Get("[stackable type]").Contains("[recipe]")) continue;
    Count("recipe");
    var skill = Get("[minimum itemmaking level]");
    if (skill.Length == 0) continue;
    if (skill.Length != 2 || int.Parse(skill[1]) is < 1 or > 8) throw new InvalidDataException($"{id}");
    Count("marked");
    Count("category " + skill[0]);
    if (root.Any(s => s.Name == "[maintain ability]")) { Count("inherit"); continue; }
    if (root.Any(s => s.Name == "[item category]"))
    {
        Count("category flag " + string.Join(" ", Get("[item category]")));
        continue;
    }
    int[] input = Get("[input item]").Select(int.Parse).ToArray();
    int[] output = Get("[output item]").Select(int.Parse).ToArray();
    int[] data = Get("[int data]").Select(int.Parse).ToArray();
    if (data.Length > 0)
    {
        if (input.Length + output.Length != 0 || data[0] <= 0 || data.Length != 5 + 2 * data[0]
            || data[^4] != 1 || data[^1] != 0) throw new InvalidDataException($"未知编码 {id}");
        input = data[1..^4];
        output = data[^3..^1];
    }
    if (input.Length == 0 || input.Length % 2 != 0 || input.Concat(output).Any(v => v <= 0))
    { Count("invalid"); continue; }
    if (input.Where((_, i) => i % 2 == 0).Any(x => !stacks.ContainsKey(x))) { Count("other input"); continue; }
    if (output.Length != 2 || output[1] != 1 || !equips.TryGetValue(output[0], out var item))
    { Count("other output"); continue; }
    Count("candidate");
    Count(data.Length > 0 ? "encoded" : "explicit");
    var eq = PvfDocument.TryOpen(archive, "equipment/" + item.RelativePath, PvfPreamble.Ignore)?.AtRoot().Sections;
    string Field(string key) => eq?.FirstOrDefault(s => s.Name == key)?.Values.Select(Value).FirstOrDefault() ?? "?";
    var rarity = Field("[rarity]");
    var type = Field("[equipment type]");
    var group = Get("[creation rate]").Length > 0 ? "creation" : "other";
    if (group == "creation") Count("creation category " + skill[0]);
    if (rarity == "?" || type == "?") throw new InvalidDataException($"找不到成品字段 {id}");
    if (rarity != "5" && type is not ("[title]" or "[title name]")) Count("eligible by rarity and type");
    Count($"{group} output rarity {rarity}");
    Count($"{group} output type {type}");
    if (args.Contains("--all") || id is 5211 or 2631000 or 10087140 or 10087141 or 10087628)
        Console.WriteLine($"{id}\t{string.Join(' ', skill)}\tmin={string.Join(' ', Get("[minimum level]"))}\t{output[0]}\t{type}\trarity={rarity}\t{group}");
}
foreach (var (key, count) in counts) Console.WriteLine($"{key}: {count}");
if (counts["recipe"] != 9268 || counts["marked"] != 7579 || counts["candidate"] != 6899
    || counts["eligible by rarity and type"] != 2503 || counts["creation output rarity 2"] != 760)
    throw new InvalidDataException("分类计数与 0.4.2 基准不符");
