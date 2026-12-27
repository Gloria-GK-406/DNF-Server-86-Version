using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Persistence;

/// <summary>Full character entry and character deletion share the crafting store's rows.</summary>
public interface ICharacterItemMakingTable
{
    ValueTask<IReadOnlyList<CharacterSkillPointSlotState>> ReadNonzeroAsync(CharacterId characterId, CancellationToken ct);
    ValueTask DeleteAsync(CharacterId characterId, CancellationToken ct);
}
