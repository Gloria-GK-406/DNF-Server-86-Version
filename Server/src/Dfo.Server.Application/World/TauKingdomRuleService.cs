using Dfo.Server.Abstractions.World;

namespace Dfo.Server.Application.World;

internal sealed class TauKingdomRuleService(ITauKingdomContentSource source, DungeonTicketRuleService tickets) : ITauKingdomRuleService
{
    internal const int DungeonId = 3700;
    public bool Supports(int dungeonId) => dungeonId == DungeonId;
    public ValueTask<int> TicketItemIdAsync(CancellationToken ct) => tickets.ItemIdAsync(DungeonId, ct);

    public async ValueTask<TauKingdomDefinition> DefinitionAsync(CancellationToken ct)
    {
        var definition = await source.ReadAsync(ct).ConfigureAwait(false);
        await tickets.RequireMatchAsync(DungeonId, definition.Dungeon, ct).ConfigureAwait(false);
        return definition;
    }
}
