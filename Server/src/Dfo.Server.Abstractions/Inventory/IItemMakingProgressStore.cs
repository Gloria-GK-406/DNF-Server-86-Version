using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Inventory;

/// <summary>Per-character cumulative crafting points. Missing categories read as zero.</summary>
public interface IItemMakingProgressStore
{
    ValueTask<int> ReadAsync(CharacterId characterId, byte category, CancellationToken ct);

    /// <summary>Replaces the total inside the caller's domain transaction.</summary>
    ValueTask WriteAsync(CharacterId characterId, byte category, int points, CancellationToken ct);
}
