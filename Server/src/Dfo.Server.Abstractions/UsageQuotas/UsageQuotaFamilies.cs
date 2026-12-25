using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;

namespace Dfo.Server.Abstractions.UsageQuotas;

/// <summary>The absolute quota states the client is sent.</summary>
public enum UsageQuotaClientView
{
    /// <summary>No state of its own: another projection shows the counter, or the client never sees it.</summary>
    None,
    Consumable, Premium, MirrorDungeon, DimensionDungeon, DespairTower, AltarDungeon, TournamentDungeon, HerasDungeon,
    GoldSilverHorn, ReviveCoin, LostLand, MoroLaboratory, RoundTable, BattleshipGracia, ThreeKingdoms, GothicParty,
    EpicRoad, AntonConquest,
}

/// <summary>What the layers have to agree on about a quota family, declared once per family.</summary>
/// <remarks>
/// What only one layer decides stays there: the stored key and table with persistence, the values a counter may
/// hold and when settling it announces a refresh with the quota domain, the bytes with the protocol.
/// </remarks>
public static class UsageQuotaFamilies
{
    private sealed record Declaration(UsageQuotaClientView View, ImmutableArray<string>? Counters = null);

    private static readonly FrozenDictionary<UsageQuotaFamily, Declaration> Declarations =
        Enum.GetValues<UsageQuotaFamily>().ToFrozenDictionary(family => family, Declare);

    /// <summary>The state the client is sent for this family.</summary>
    public static UsageQuotaClientView ClientView(UsageQuotaFamily family) => Declarations[family].View;

    /// <summary>
    /// Whether the family has a counter of this exact name. A family that builds names from item, dungeon or
    /// sequence ids declares none and accepts any here; its own rules judge those names.
    /// </summary>
    public static bool HasCounter(UsageQuotaKey key) =>
        Declarations[key.Family].Counters is not { } counters || counters.Contains(key.Name);

    private static Declaration Declare(UsageQuotaFamily family) => family switch
    {
        UsageQuotaFamily.Consumable => new(UsageQuotaClientView.Consumable),
        UsageQuotaFamily.Premium => new(UsageQuotaClientView.Premium),
        UsageQuotaFamily.MirrorDungeon => new(UsageQuotaClientView.MirrorDungeon, ["entries", "clears", "daily-reward"]),
        UsageQuotaFamily.DimensionDungeon => new(UsageQuotaClientView.DimensionDungeon, ["entries", "bonus"]),
        UsageQuotaFamily.DespairTower => new(UsageQuotaClientView.DespairTower, ["entries", "clears"]),
        UsageQuotaFamily.AltarDungeon => new(UsageQuotaClientView.AltarDungeon, Names(DungeonQuotaIds.Altars.Select(altar => altar.DungeonId))),
        UsageQuotaFamily.TournamentDungeon => new(UsageQuotaClientView.TournamentDungeon, Names(DungeonQuotaIds.Tournament)),
        UsageQuotaFamily.HerasDungeon => new(UsageQuotaClientView.HerasDungeon, ["entries", "bonus"]),
        UsageQuotaFamily.GoldSilverHorn => new(UsageQuotaClientView.GoldSilverHorn, ["entries"]),
        UsageQuotaFamily.ReviveCoin => new(UsageQuotaClientView.ReviveCoin, ["claim"]),
        // Quest list and completion projections already show this claim's effects.
        UsageQuotaFamily.GiantDragonCrystalExchange => new(UsageQuotaClientView.None),
        UsageQuotaFamily.LostLand => new(UsageQuotaClientView.LostLand, ["entries", "bonus"]),
        UsageQuotaFamily.AncientGate => new(UsageQuotaClientView.None, ["equipment-attempt"]),
        UsageQuotaFamily.MoroLaboratory => new(UsageQuotaClientView.MoroLaboratory, ["entries"]),
        UsageQuotaFamily.RoundTable => new(UsageQuotaClientView.RoundTable),
        UsageQuotaFamily.BattleshipGracia => new(UsageQuotaClientView.BattleshipGracia),
        UsageQuotaFamily.ThreeKingdoms => new(UsageQuotaClientView.ThreeKingdoms),
        UsageQuotaFamily.DailyBossTower => new(UsageQuotaClientView.None, ["recommended-clears", "page-clears", "page-claims", "tower-clear"]),
        UsageQuotaFamily.GothicParty => new(UsageQuotaClientView.GothicParty, ["entries"]),
        UsageQuotaFamily.EpicRoad => new(UsageQuotaClientView.EpicRoad, ["entries", "bonus"]),
        UsageQuotaFamily.TreasureCity => new(UsageQuotaClientView.None, ["entries", "recommended-clears"]),
        UsageQuotaFamily.AntonConquest => new(UsageQuotaClientView.AntonConquest),
    };

    // The legacy counter names are the exact invariant decimal spelling of the dungeon id.
    private static ImmutableArray<string> Names(IEnumerable<int> dungeonIds) =>
        [.. dungeonIds.Select(id => id.ToString(CultureInfo.InvariantCulture))];
}
