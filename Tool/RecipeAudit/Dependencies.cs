using Dfo.Server.Abstractions.Inventory;

internal sealed record Source(int Item, string Kind, string Entry, string Conditions,
    RecipeAmount[] Requires, string Exclusion = "");

internal sealed class Dependencies
{
    public ILookup<int, Source> Sources { get; }
    public Dictionary<int, int> Depth { get; } = [];
    public Dictionary<int, int> Cycles { get; } = [];

    public Dependencies(IEnumerable<Source> sources)
    {
        Sources = sources.ToLookup(x => x.Item);
        // One complete alternative suffices. Never seed a cycle from its own output.
        var pending = Sources.SelectMany(g => g).Where(s => s.Exclusion == "").ToList();
        for (var depth = 0; ; depth++)
        {
            var next = pending.Where(s => s.Requires.All(a => Depth.ContainsKey(a.ItemId)))
                .Select(s => s.Item).ToHashSet();
            if (next.Count == 0) break;
            foreach (var id in next) Depth.Add(id, depth);
            pending.RemoveAll(s => next.Contains(s.Item));
        }
        var blocked = pending.ToLookup(s => s.Item);
        var stack = new Stack<int>();
        var open = new HashSet<int>();
        var index = new Dictionary<int, int>();
        var low = new Dictionary<int, int>();
        foreach (var group in blocked)
            if (!index.ContainsKey(group.Key)) Visit(group.Key);

        // Tarjan on the residual dependencies. Report membership, not causality.
        void Visit(int id)
        {
            index[id] = low[id] = index.Count;
            stack.Push(id);
            open.Add(id);
            var self = false;
            foreach (var dep in blocked[id].SelectMany(s => s.Requires).Select(a => a.ItemId))
            {
                if (!blocked.Contains(dep)) continue;
                self |= dep == id;
                if (!index.ContainsKey(dep))
                {
                    Visit(dep);
                    low[id] = Math.Min(low[id], low[dep]);
                }
                else if (open.Contains(dep)) low[id] = Math.Min(low[id], index[dep]);
            }
            if (index[id] != low[id]) return;
            var members = new List<int>();
            do
            {
                members.Add(stack.Pop());
                open.Remove(members[^1]);
            } while (members[^1] != id);
            if (!self && members.Count == 1) return;
            var key = members.Min();
            foreach (var member in members) Cycles.Add(member, key);
        }
    }

    public string Status(int id) => Depth.TryGetValue(id, out var depth) ? $"候选链/{depth}"
        : Cycles.TryGetValue(id, out var key) ? $"无起点环/{key}"
        : !Sources.Contains(id) ? "未见来源"
        : Sources[id].All(s => s.Exclusion != "") ? "仅排除项" : "前置未闭合";

    public static void Test()
    {
        static Source Edge(int item, params int[] deps) =>
            new(item, "test", "", "", deps.Select(id => new RecipeAmount(id, 1)).ToArray());
        var graph = new Dependencies([Edge(2, 1), Edge(1, 2), Edge(3, 3), Edge(4, 2, 5), Edge(5),
            Edge(6, 7), Edge(7, 6), Edge(7, 5), Edge(8, 9), Edge(1) with { Exclusion = "disabled" }]);
        if (graph.Depth.Count != 3 || graph.Depth[6] != 2 || graph.Cycles.Count != 3 ||
            graph.Cycles[2] != 1 || graph.Cycles[3] != 3 || graph.Status(4) != "前置未闭合" ||
            graph.Status(9) != "未见来源") throw new InvalidDataException("Dependency checks failed.");
    }
}
