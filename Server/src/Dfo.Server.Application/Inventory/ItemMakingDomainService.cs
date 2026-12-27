using System.Collections.Immutable;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed record ItemMakingDecision(int Level, int PointsAfter, ItemMakingChange? Change, byte Upgrade,
    CraftMasteryBonus Bonus);

internal readonly record struct CraftMasteryBonus(int SavedPercent, int ExtraRareWeight, int QualityFloor)
{
    public static CraftMasteryBonus ForDifference(int difference) => difference switch
    {
        <= 0 => default,
        1 => new(5, 100, 30),
        2 => new(10, 200, 50),
        3 => new(15, 400, 65),
        _ => new(20, 500, 80)
    };

    public ImmutableArray<RecipeAmount> NetCosts(IEnumerable<RecipeAmount> costs) =>
        costs.GroupBy(x => x.ItemId).Select(g => new RecipeAmount(g.Key, g.Sum(x => x.Count)))
            .Select(NetCost).ToImmutableArray();

    // Only clear cubes, cloth/leather, hardeners, whetstones, lower elemental crystals and clear stones.
    public RecipeAmount NetCost(RecipeAmount cost) =>
        cost.ItemId is 3037 or (>= 3134 and <= 3141) or (>= 3152 and <= 3160) or 3166 or 3174
            ? cost with { Count = cost.Count - (int)((long)cost.Count * SavedPercent / 100) }
            : cost;
}

internal sealed class ItemMakingRuleService(IItemMakingDefinitionSource definitions)
{
    internal ItemMakingDecision Prepare(ItemMakingRequirement drawing, byte category, int characterLevel, int points, int seed, bool conversion) =>
        Decide(definitions.Load(), category, drawing.Level, characterLevel, points, drawing.RollReinforcement, new Random(seed).Next, conversion);

    // A21's localized category table at RVA 0x126D38C, in wire order.
    internal static byte Category(string name) => name switch
    {
        "weapon" => 0, "cloth" => 1, "leather" => 2, "larmor" => 3, "harmor" => 4, "plate" => 5,
        "amulet" => 6, "wrist" => 7, "ring" => 8, "support" => 9, "magic stone" => 10,
        _ => throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Unknown item making category.")
    };

    internal static ItemMakingDecision Decide(ItemMakingTable table, byte category, int difficulty,
        int characterLevel, int points, bool reinforce, Func<int, int> draw, bool conversion = false)
    {
        if (difficulty < 1 || difficulty > table.Levels.Length || category >= 11
            || characterLevel < 1 || points is < 0 or > ushort.MaxValue)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid item making state.");

        // Use the pre-craft level. The drawing's character level was checked independently by SourceAsync.
        var level = 1;
        while (level < table.Levels.Length && table.Levels[level].CharacterLevel <= characterLevel
            && table.Levels[level].Points <= points)
            level++;

        // Support and magic stone have no low-level training drawings in this archive.
        var ordinary = !conversion && category < 9;
        var difference = level - difficulty;
        var minimumLevel = Math.Max(1, difficulty - 1);
        if (ordinary && level < minimumLevel)
            throw new OpeningRejectedException(OpeningRejection.ItemMakingLevelTooLow,
                $"Craft category {category} level {level}, drawing level {difficulty}.")
            {
                LevelShortfall = new(category, minimumLevel, level)
            };
        var bonus = ordinary ? CraftMasteryBonus.ForDifference(difference) : default;
        byte upgrade = 0;
        if (reinforce && !conversion)
        {
            var row = table.Upgrades[level];
            var band = draw(10000) < row.Common.Weight - bonus.ExtraRareWeight ? row.Common : row.Rare;
            // 70 ImportItemMakingSkill uses thousandths, with the final bucket one unit shorter.
            upgrade = (byte)(band.Minimum + draw((band.Maximum - band.Minimum) * 1000 + 999) / 1000);
        }

        if (level == table.Levels.Length) return new(level, points, null, upgrade, bonus);
        var cap = table.Levels.FirstOrDefault(x => x.CharacterLevel > characterLevel)?.Points
            ?? table.Levels[^1].Points;
        if (points >= cap)
            return new(level, points, new(category, 0, ItemMakingStatus.CharacterLevelLimit), upgrade, bonus);
        if (difference >= table.LevelDifferenceLimit)
            return new(level, points, new(category, 0, ItemMakingStatus.DrawingTooLow), upgrade, bonus);
        var gain = Math.Min(cap - points, ordinary ? difference switch
        {
            -1 => 3 + draw(3),
            0 => 2 + draw(2),
            _ => 1 + draw(2)
        } : table.GainBase + draw(table.GainRange));
        return new(level, points + gain, new(category, checked((ushort)gain), ItemMakingStatus.Gained), upgrade, bonus);
    }
}

internal sealed class ItemMakingDomainService(ItemMakingRuleService rules,
    IItemMakingProgressStore progress, ICharacterDomainService characters)
{
    internal async ValueTask<ItemMakingDecision> PrepareAsync(CharacterId id, ItemMakingRequirement drawing,
        CancellationToken ct, bool conversion = false)
    {
        var category = ItemMakingRuleService.Category(drawing.Category);
        var character = await characters.Get(id).ProgressAsync(ct).ConfigureAwait(false)
            ?? throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Missing crafting character.");
        var points = await progress.ReadAsync(id, category, ct).ConfigureAwait(false);
        return rules.Prepare(drawing, category, character.Level, points, Random.Shared.Next(), conversion);
    }

    internal ValueTask ApplyAsync(CharacterId id, ItemMakingDecision decision, CancellationToken ct) =>
        decision.Change is { Gain: > 0 } change
            ? progress.WriteAsync(id, change.Category, decision.PointsAfter, ct)
            : ValueTask.CompletedTask;
}
