using Dfo.Server.Abstractions.World;

namespace Dfo.Server.Application.World;

internal sealed class SouthernDaleRuleService(ISouthernDaleContentSource content, DungeonTicketRuleService tickets) : ISouthernDaleRuleService
{
    internal const int DungeonId = 100;
    /// <summary>The calendar entry the dungeon's PVF <c>[schedule]</c> names; the content source rejects any other.</summary>
    internal const int ScheduleEventId = 2330;
    public bool Supports(int dungeonId) => dungeonId == DungeonId;
    public ValueTask<int> TicketItemIdAsync(CancellationToken ct) => tickets.ItemIdAsync(DungeonId, ct);

    public async ValueTask<SouthernDaleDefinition> DefinitionAsync(CancellationToken ct)
    {
        var definition = await content.ReadAsync(ScheduleEventId, ct).ConfigureAwait(false);
        await tickets.RequireMatchAsync(DungeonId, definition.Dungeon, ct).ConfigureAwait(false);
        return definition;
    }
}
