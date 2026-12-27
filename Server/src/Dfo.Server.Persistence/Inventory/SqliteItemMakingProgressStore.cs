using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Characters;
using Dfo.Server.Persistence.Database;

namespace Dfo.Server.Persistence.Inventory;

internal sealed class SqliteItemMakingProgressStore(SqliteDatabase database)
    : IItemMakingProgressStore, ICharacterItemMakingTable
{
    public async ValueTask<int> ReadAsync(CharacterId characterId, byte category, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(category, (byte)10);
        // At most eleven rows. Entry and crafting share the same owner-scoped, rollback-aware read.
        var rows = await ReadNonzeroAsync(characterId, ct).ConfigureAwait(false);
        foreach (var row in rows)
            if (row.SlotIndex == category) return row.Value;
        return 0;
    }

    public ValueTask<IReadOnlyList<CharacterSkillPointSlotState>> ReadNonzeroAsync(
        CharacterId characterId, CancellationToken ct) =>
        database.ReadAllAsync(
            """
            SELECT category, points FROM character_item_making_progress
            WHERE character_id = @id AND points > 0 ORDER BY category;
            """, SqliteOwner.Character(characterId.Value), p => p.AddWithValue("@id", characterId.Value),
            row => new CharacterSkillPointSlotState(row.GetByte(0), row.GetInt32(1)), ct);

    public async ValueTask WriteAsync(CharacterId characterId, byte category, int points, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(category, (byte)10);
        ArgumentOutOfRangeException.ThrowIfNegative(points);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(points, (int)ushort.MaxValue);
        await database.ExecuteAsync(
            """
            INSERT INTO character_item_making_progress(character_id, category, points)
            VALUES (@id, @category, @points)
            ON CONFLICT(character_id, category) DO UPDATE SET points = excluded.points;
            """, p =>
            {
                p.AddWithValue("@id", characterId.Value);
                p.AddWithValue("@category", category);
                p.AddWithValue("@points", points);
            }, ct).ConfigureAwait(false);
    }

    public async ValueTask DeleteAsync(CharacterId characterId, CancellationToken ct) =>
        _ = await database.ExecuteAsync("DELETE FROM character_item_making_progress WHERE character_id = @id;",
            p => p.AddWithValue("@id", characterId.Value), ct).ConfigureAwait(false);
}
