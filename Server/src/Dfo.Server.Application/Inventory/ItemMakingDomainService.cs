using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed record ItemMakingDecision(int Level, int PointsAfter, ItemMakingChange? Change, byte Upgrade);

internal sealed class ItemMakingRuleService(IItemMakingDefinitionSource definitions)
{
    internal ItemMakingDecision Prepare(ItemMakingRequirement drawing, byte category, int characterLevel, int points, int seed) =>
        Decide(definitions.Load(), category, drawing.Level, characterLevel, points, drawing.RollReinforcement, new Random(seed).Next);

    // A21's localized category table at RVA 0x126D38C, in wire order.
    internal static byte Category(string name) => name switch
    {
        "weapon" => 0, "cloth" => 1, "leather" => 2, "larmor" => 3, "harmor" => 4, "plate" => 5,
        "amulet" => 6, "wrist" => 7, "ring" => 8, "support" => 9, "magic stone" => 10,
        _ => throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Unknown item making category.")
    };

    internal static ItemMakingDecision Decide(ItemMakingTable table, byte category, int difficulty,
        int characterLevel, int points, bool reinforce, Func<int, int> draw)
    {
        if (difficulty < 1 || difficulty > table.Levels.Length || category >= 11
            || characterLevel < 1 || points is < 0 or > ushort.MaxValue)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid item making state.");

        // Both thresholds are cumulative. Difficulty is a recommendation, separate from the
        // drawing's ordinary character-level restriction, which SourceAsync already checked.
        var level = 1;
        while (level < table.Levels.Length && table.Levels[level].CharacterLevel <= characterLevel
            && table.Levels[level].Points <= points)
            level++;

        byte upgrade = 0;
        if (reinforce)
        {
            var row = table.Upgrades[level];
            var band = draw(10000) < row.Common.Weight ? row.Common : row.Rare;
            // 70 ImportItemMakingSkill uses thousandths, with the final bucket one unit shorter.
            upgrade = (byte)(band.Minimum + draw((band.Maximum - band.Minimum) * 1000 + 999) / 1000);
        }

        if (level == table.Levels.Length) return new(level, points, null, upgrade);
        var cap = table.Levels.FirstOrDefault(x => x.CharacterLevel > characterLevel)?.Points
            ?? table.Levels[^1].Points;
        if (points >= cap)
            return new(level, points, new(category, 0, ItemMakingStatus.CharacterLevelLimit), upgrade);
        if (level - difficulty >= table.LevelDifferenceLimit)
            return new(level, points, new(category, 0, ItemMakingStatus.DrawingTooLow), upgrade);
        var gain = Math.Min(cap - points, table.GainBase + draw(table.GainRange));
        return new(level, points + gain, new(category, checked((ushort)gain), ItemMakingStatus.Gained), upgrade);
    }
}

internal sealed class ItemMakingDomainService(ItemMakingRuleService rules,
    IItemMakingProgressStore progress, ICharacterDomainService characters)
{
    internal async ValueTask<ItemMakingDecision> PrepareAsync(CharacterId id, ItemMakingRequirement drawing,
        CancellationToken ct)
    {
        var category = ItemMakingRuleService.Category(drawing.Category);
        var character = await characters.Get(id).ProgressAsync(ct).ConfigureAwait(false)
            ?? throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Missing crafting character.");
        var points = await progress.ReadAsync(id, category, ct).ConfigureAwait(false);
        return rules.Prepare(drawing, category, character.Level, points, Random.Shared.Next());
    }

    internal ValueTask ApplyAsync(CharacterId id, ItemMakingDecision decision, CancellationToken ct) =>
        decision.Change is { Gain: > 0 } change
            ? progress.WriteAsync(id, change.Category, decision.PointsAfter, ct)
            : ValueTask.CompletedTask;
}
