using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>
/// An upgrade ticket whose PVF shape only its owning content describes, such as an activity's own tool. The shared
/// reinforcement source asks the reader registered for the item instead of reading it as a random ticket.
/// </summary>
internal interface IPvfUpgradeTicketReader
{
    /// <summary>All listed items are excluded from generic portable upgrades. Only a validated ticket uses this reader.</summary>
    IEnumerable<(int ItemId, bool UseReader)> Bindings(PvfArchive archive);

    /// <summary>Reads the ticket from its stackable script, or null when the script does not describe one.</summary>
    EquipmentUpgradeTicketDefinition? Read(PvfArchive archive, string path, PvfDocument document);
}
