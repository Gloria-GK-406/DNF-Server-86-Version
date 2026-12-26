using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Microsoft.Extensions.Logging.Abstractions;

internal sealed class Sources(PvfArchiveProvider provider, PvfItemPlacementDefinitionSource placement,
    PvfPackageOpeningDefinitionSource packages, PvfCeraShopDefinitionSource cera)
{
    private readonly List<Source> rows = [];
    public readonly SortedDictionary<string, int> Scanned = new(StringComparer.Ordinal);

    public async Task<List<Source>> ReadAsync(IEnumerable<int> stackables)
    {
        Drops();
        await DisjointAsync();
        await ShopsAsync();
        await CeraAsync();
        await RewardsAsync();
        foreach (var id in stackables)
        {
            if (await packages.GetAsync(id, default) is not { Kind: not OpeningPackageKind.Unsupported } box)
                continue;
            var key = "box." + box.Kind;
            Scanned[key] = Scanned.GetValueOrDefault(key) + 1;
            var costs = new List<RecipeAmount> { new(id, box.SourceCount) };
            if (box.MaterialItemId > 0) costs.Add(new(box.MaterialItemId, box.MaterialCount));
            void Add(OpeningReward reward, string condition)
            {
                if (reward.ItemId <= 0 || reward.Count <= 0) return;
                rows.Add(new(reward.ItemId, "box", id.ToString(),
                    $"{box.Kind} {condition} count={reward.Count} period={reward.PeriodDays} gold={box.GoldCost} expand={box.ExpandsWhenGranted}",
                    costs.ToArray(), string.Join('|', box.Diagnostics)));
            }
            foreach (var reward in box.FixedRewards) Add(reward, "fixed");
            foreach (var category in box.Categories)
                foreach (var reward in category.Rewards) Add(reward, $"choose={box.SelectionCount} {category.Key}");
            foreach (var pool in box.Pools.Where(p => p.Draws > 0))
                foreach (var choice in pool.Choices.Where(c => c.Weight > 0))
                    Add(choice.Reward, $"draws={pool.Draws} job={pool.Job} weight={choice.Weight}");
        }
        return rows;
    }

    private async Task DisjointAsync()
    {
        // A concrete roll is a witness, not an exhaustive list of possible outcomes.
        var service = new EquipmentDisjointRuleService(new PvfEquipmentDisjointDefinitionSource(provider));
        var inputs = rows.Where(s => s.Kind == "equipmentPool" && s.Exclusion == "")
            .Select(s => s.Item).Distinct().Order().ToArray();
        Scanned["disjointEquipment"] = inputs.Length;
        foreach (var id in inputs)
        {
            var result = await service.ResolveAsync(new(id, new ItemSnapshot { ItemId = id }),
                EquipmentDisjointSettings.System, id, default);
            if (result.Rejection != EquipmentDisjointRejection.None || result.Rewards is null) continue;
            foreach (var reward in result.Rewards)
                rows.Add(new(reward.ItemId, "disjoint", id.ToString(),
                    $"SystemNpc seed={id} count={reward.Count}", [new(id, 1)]));
        }
    }

    private void Drops()
    {
        var pools = new PvfDropItemPoolSource(provider);
        var table = new PvfDropRateTableSource(provider).Load(DropRateTables.Monster);
        foreach (var family in Enum.GetValues<DropItemFamily>())
        {
            var pool = pools.Load(family);
            var count = 0;
            // Match DropRules.KindOf. A positive base rate is only a static witness.
            DropRateSlot[] slots = family == DropItemFamily.Stackable
                ? [DropRateSlot.ItemType1, DropRateSlot.ItemType3] : [DropRateSlot.ItemType2];
            for (var grade = 0; grade <= 255; grade++)
            foreach (var rarity in Enum.GetValues<DropRarity>())
            {
                var bucket = pool.Bucket(grade, rarity);
                if (bucket.Count == 0) continue;
                var witness = (from slot in slots
                               let weight = table.LadderFor(slot)?.WeightOf((int)rarity) ?? 0
                               where weight > 0
                               from level in table.GradeBands.Keys.Order()
                               where table.GradeBands[level].Covers(grade)
                               let rate = table.BandFor(level)?.RateOf(slot) ?? 0
                               where rate > 0
                               select $"slot={slot} level={level} base={rate} rarityWeight={weight}").FirstOrDefault();
                foreach (var entry in bucket)
                    rows.Add(new(entry.ItemId, family == DropItemFamily.Stackable ? "pool" : "equipmentPool",
                        $"{grade}/{(int)rarity}", $"weight={entry.Weight} {witness}", [],
                        witness is null ? "无怪物基础档见证" : ""));
                count += bucket.Count;
            }
            if (count != pool.Count) throw new InvalidDataException($"Incomplete {family} pool {count}/{pool.Count}");
            Scanned[family.ToString()] = count;
        }

        var drops = new PvfIndependentDropTableSource(provider).Load();
        Scanned["independentRows"] = drops.Rows.Length;
        foreach (var row in drops.Rows)
        {
            var chances = row.Fields.Skip(3).Take(5).ToArray();
            var attempts = row.Fields.Skip(8).Take(4).ToArray();
            void Add(int item, string weight)
            {
                var excluded = drops.DisabledRecipeIds.Contains(item) ? "disabled recipe"
                    : drops.Items.GetValueOrDefault(item) is null ? "缺元数据"
                    : chances.Max() <= 0 || attempts.Max() <= 0 || row.Fields[12] <= 0 ? "无正抽取"
                    : row.MinimumLevel > 86 || row.MaximumLevel > 0 && row.MaximumLevel < row.MinimumLevel ? "等级范围" : "";
                rows.Add(new(item, "independent", $"{row.SourceType}/{row.SourceId}/{row.Ordinal}",
                    $"level={row.MinimumLevel}-{row.MaximumLevel} weight={weight} ppm={string.Join('/', chances)} attempts={string.Join('/', attempts)} cap={row.Fields[12]}",
                    [], excluded));
            }
            if (row.PoolMode == 0) Add(row.ItemId, "direct");
            else foreach (var choice in row.Choices.Where(c => c.Weight > 0)) Add(choice.ItemId, choice.Weight.ToString());
        }
        var world = new PvfWorldDropTableSource(provider).Load();
        Scanned["worldLevels"] = world.Count;
        foreach (var group in world)
            foreach (var e in group.Entries.Where(e => e.Weight > 0))
                rows.Add(new(e.ItemId, "world", group.Level.ToString(), $"weight={e.Weight}", []));
        var monsters = new PvfMonsterDeclaredDropTableSource(provider).Load();
        Scanned["declaredMonsters"] = monsters.Count;
        foreach (var monster in monsters)
            foreach (var entry in monster.Entries)
                rows.Add(new(entry.Item.ItemId, "monster", monster.MonsterId.ToString(), $"weight={entry.Weight}", []));
    }

    private void SecretShops()
    {
        var source = new PvfDungeonSecretShopContentSource(provider, NullLogger<PvfDungeonSecretShopContentSource>.Instance);
        var secret = source.Read();
        var rules = new DungeonSecretShopRuleService(source);
        var witnesses = new Dictionary<DungeonSecretShopPool, string>();
        // Exercise the actual selection code at each positive weight boundary. Only the
        // dungeon ID and basis level come from PVF. Ordinary-mode admission is untested.
        foreach (var (id, path) in PvfListFile.Paths(provider.Archive, "dungeon/dungeon.lst", prefix: "dungeon/").OrderBy(p => p.Key))
        {
            if (PvfDocument.TryOpen(provider.Archive, path)?.AtRoot().Sections
                .FirstOrDefault(s => s.Name == "[basis level]")?.Values is not
                [{ Kind: PvfTokenKind.Int32, Value: > 0 and <= 255 and var level }]) continue;
            var layout = new DungeonLayout(id, 0, 1, 1, default, default, 0, 0,
                new Dictionary<MazeCell, DungeonCellDefinition>(), (byte)level);
            var section = secret.Levels.FirstOrDefault(r => level >= r.Minimum && level <= r.Maximum);
            var dungeon = secret.DungeonWeights.Where(r => r.Group == id).ToArray();
            var weights = dungeon.Length > 0 ? dungeon : secret.LevelWeights.Where(r => r.Group == section?.Id).ToArray();
            if (weights.Length == 0) continue;
            for (var entry = 1; entry <= weights[0].Weights.Count; entry++)
            {
                var roll = 0;
                foreach (var w in weights.Where(w => w.Weights[entry - 1] > 0))
                {
                    if (rules.Choose(layout, entry, _ => roll).Pool is { } selected)
                        witnesses.TryAdd(selected, $"ordinaryDungeon={id} level={level} entry={entry} npcRoll={roll}");
                    roll += w.Weights[entry - 1];
                }
            }
        }
        Scanned["secretPools"] = secret.Pools.Count;
        Scanned["secretSelectedPools"] = witnesses.Count;
        foreach (var pool in secret.Pools)
        {
            var roll = 0;
            foreach (var c in pool.Candidates)
            {
                var item = c.Item;
                var selected = witnesses.TryGetValue(pool, out var witness);
                var first = roll;
                if (selected && DungeonSecretShopRuleService.DrawOffer(pool.NpcId, pool, _ => Interlocked.Exchange(ref first, 0))
                    .Items[0] != item) throw new InvalidDataException("Unexpected secret shop draw.");
                rows.Add(new(item.ItemId, "secret", $"{pool.NpcId}/{pool.Group}",
                    $"dungeon={pool.IsDungeon} draws={pool.DrawCount} weight={c.Weight} price={item.UnitPrice} " +
                    $"stock={item.RemainingCount} itemRoll={roll} {witness}",
                    item.CostItemId > 0 ? [new(item.CostItemId, item.UnitPrice)] : [],
                    selected ? "" : "未在普通模式样例选中此池"));
                roll += c.Weight;
            }
        }
    }

    private async Task ShopsAsync()
    {
        var archive = provider.Archive;
        SecretShops();
        var shops = new PvfNpcShopDefinitionSource(provider);
        var defaults = new HashSet<(int, int)>();
        async Task Read(NpcShopDefinition shop, string kind)
        {
            Scanned[kind] = Scanned.GetValueOrDefault(kind) + 1;
            foreach (var (page, index) in shop.Pages.Select((page, index) => (page, index)))
            foreach (var id in page.ItemIds.Distinct().Where(id => id > 0))
            {
                var item = await shops.GetItemAsync(id, default);
                var dest = await placement.GetAsync(id, default);
                var exclusion = shop.VisibleOnDungeonClear ? "通关房商店"
                    : item is not { IsReadable: true } || item.GoldPrice is null && item.Materials.Count == 0 ? "价格不可用"
                    : dest is not { ItemKind: > 0, WorldClass: ItemWorldClass.Interchangeable or ItemWorldClass.Equipment }
                        ? "放置不可用" : "";
                rows.Add(new(id, kind, $"{shop.NpcId}/{shop.ShopId}/{index}",
                    $"job={page.Job} expert={page.ExpertJob}/{page.MinimumExpertJobLevel} price={item?.GoldPrice} add={item?.AddPrice} limit={item?.Limit}",
                    item?.Materials.Select(m => new RecipeAmount(m.ItemId, m.Count)).ToArray() ?? [], exclusion));
            }
        }
        foreach (var npc in archive.ReadList("npc/npc.lst").Entries.Select(x => x.Id).Distinct())
            if (await shops.GetShopAsync(npc, default) is { } shop && defaults.Add((npc, shop.ShopId)))
                await Read(shop, "shop");

        foreach (var (id, relative) in archive.ReadList("itemshop/itemshop.lst").Entries)
        {
            var path = "itemshop/" + relative;
            if (archive.FindFile(path) < 0) path = path.Insert(path.LastIndexOf('/') + 1, "(r)");
            var script = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore);
            if (script?.Sections.FirstOrDefault(s => s.Name == "[NPC]")?.Values is
                [{ Kind: PvfTokenKind.Int32, Value: var npc }] && !defaults.Contains((npc, id))
                // Menu 20 is the service list, not a purchasable variant of Roger's shop.
                && (npc, id) != (29, 20) && await shops.GetShopVariantAsync(npc, id, default) is { } shop)
                await Read(shop, "variant");
        }
    }

    private async Task CeraAsync()
    {
        // Probe candidate keys only. A token is never evidence without a matching product.
        var catalog = PvfDocument.Open(provider.Archive, "etc/cerashop.etc");
        var seen = new HashSet<int>();
        var count = 0;
        foreach (var id in catalog.Sections.SelectMany(s => s.Values)
                     .Where(t => t.Kind == PvfTokenKind.Int32).Select(t => t.Value).Distinct())
        {
            if (await cera.GetProductAsync(id, default) is not { ItemId: > 0 } product) continue;
            count++;
            seen.Add(product.ItemId);
            var item = await cera.GetItemAsync(product.ItemId, default);
            var excluded = item is null || product.IsService || product.Price is null || product.Count <= 0
                ? "缺定义、价格、数量或服务类"
                : string.Join('|', product.Diagnostics.Concat(item.Diagnostics).Select(x => x.Code).Distinct());
            var conditions = $"{product.Category} item={product.ItemId} count={product.Count} " +
                $"gold={product.Price?.Gold} cera={product.Price?.Cera} other={product.Price?.OtherPayment} " +
                $"event={product.EventTag} level={item?.MinimumPurchaseLevel} limit={product.PurchaseRestriction}";
            rows.Add(new(product.ItemId, "cera", id.ToString(), conditions, [], excluded));
            if (item is null) continue;
            foreach (var group in item.SelectionGroups)
                foreach (var choice in group.Choices)
                    rows.Add(new(choice.ItemId, "ceraSelection", id.ToString(),
                        $"{conditions} choose={choice.Count} period={choice.UsablePeriod}", [], excluded));
        }
        var expected = await cera.ItemIdsAsync(default);
        if (!seen.SetEquals(expected))
            throw new InvalidDataException($"Cera catalog mismatch. Missing {string.Join(',', expected.Except(seen).Take(10))}, extra {string.Join(',', seen.Except(expected).Take(10))}.");
        Scanned["ceraProducts"] = count;
    }

    private async Task RewardsAsync()
    {
        var quests = new PvfQuestDefinitionSource(provider, NullLogger<PvfQuestDefinitionSource>.Instance);
        var all = await quests.GetAllAsync(default);
        Scanned["quests"] = all.Count;
        foreach (var q in all)
        {
            var costs = q.SeekingItems?.Select(r => new RecipeAmount(r.ItemId, r.RequiredCount)).ToArray() ?? [];
            void Add(QuestItemRewardRule reward, string mode)
            {
                if (reward.ItemId <= 0 || reward.Count <= 0) return;
                rows.Add(new(reward.ItemId, q.IsEventOnly == true ? "eventQuest" : "quest", q.QuestId.ToString(),
                    $"{mode} count={reward.Count} level={q.RequiredLevel} job={reward.Condition} objective={q.ObjectiveTypeCode}", costs));
            }
            foreach (var reward in q.ItemRewards.Fixed) Add(reward, "fixed");
            foreach (var reward in q.ItemRewards.Selectable) Add(reward, "select");
            foreach (var r in q.EnemyRewardItems.Where(r => r.DropRate > 0))
                rows.Add(new(r.ItemId, "questEnemy", $"{q.QuestId}/{r.DungeonId}/{r.EnemyCode}",
                    $"count={r.Count} rate={r.DropRate} difficulty={r.Difficulty}", []));
        }
        var attendance = await new PvfWeeklyAttendanceDefinitionSource(provider).ReadAsync(default);
        foreach (var reward in attendance.WeeklyRewards.Concat(attendance.CumulativeRewards))
            rows.Add(new(reward.ItemId, "event", attendance.SourcePath,
                $"attendance={reward.AttendanceNo} count={reward.Count} clears={attendance.RequiredClears} weeks={attendance.TotalWeeks}", []));
        var mahjong = await new PvfMahjongDefinitionSource(provider).ReadAsync(default);
        foreach (var r in mahjong.Rounds)
            rows.Add(new(r.RewardItem, "event", PvfMahjongDefinitionSource.Path,
                $"level={mahjong.MinimumLevel} groups={r.Groups} count={r.RewardCount}", []));
        Scanned["eventRewardRows"] = attendance.WeeklyRewards.Length + attendance.CumulativeRewards.Length + mahjong.Rounds.Length;
    }
}
