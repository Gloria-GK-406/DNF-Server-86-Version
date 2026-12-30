using Dfo.Server.Abstractions.Characters;

namespace Dfo.Server.Application.Characters;

internal sealed class CharacterSkillResetRuleService(IItemUseRuleService items) : ICharacterSkillResetRuleService
{
    public async ValueTask<bool> SupportsAsync(int itemId, CancellationToken ct) =>
        await items.RuleForAsync(itemId, ct).ConfigureAwait(false) is
            { IsReadable: true, IsConsumedOnUse: true, ResetsSkills: true };
}
