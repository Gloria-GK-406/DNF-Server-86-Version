using System.Collections.Immutable;
using Dfo.Server.Abstractions.World;

namespace Dfo.Server.Abstractions.UsageQuotas;

/// <summary>Dungeon identities shared by admission and their per-dungeon quota keys.</summary>
public static class DungeonQuotaIds
{
    public static ImmutableArray<int> Tournament { get; } = [120, 121, 122];

    public static ImmutableArray<(int DungeonId, AltarDungeonKind Kind)> Altars { get; } =
        [(11006, AltarDungeonKind.Endless), (11007, AltarDungeonKind.Ultimate)];

    public static AltarDungeonKind? AltarKind(int dungeonId)
    {
        foreach (var (id, kind) in Altars)
            if (id == dungeonId) return kind;
        return null;
    }
}
