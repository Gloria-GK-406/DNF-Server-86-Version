namespace Dfo.Server.Abstractions.Characters;

public interface ICharacterSkillResetRuleService
{
    ValueTask<bool> SupportsAsync(int itemId, CancellationToken ct);
}
