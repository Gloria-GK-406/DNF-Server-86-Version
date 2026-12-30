using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.World;

/// <summary>Entry, daily grants and online top-ups must all see the same single-use ticket.
/// The dungeon header also exists for specialized dungeons without a conventional maze.</summary>
internal sealed class DungeonTicketRuleService(IDungeonAdmissionDefinitionSource admissions,
    IItemPlacementDefinitionSource placements)
{
    public async ValueTask<DungeonRequiredItem?> ReadAsync(int dungeonId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (dungeonId <= 0) return null;
        try
        {
            var header = await admissions.GetAdmissionAsync(dungeonId, ct).ConfigureAwait(false);
            if (header is not { RequiredItems: [{ ItemId: > 0, Count: > 0, Consume: true } item], EventRequiredItems.Count: 0 }
                || header.DungeonId != dungeonId) return null;
            var declared = await placements.GetAsync(item.ItemId, ct).ConfigureAwait(false);
            if (declared is null || (declared.ItemId != 0 && declared.ItemId != item.ItemId)) return null;
            // A material band in the archive can still mean account storage or a tower-only slot.
            var placement = ItemPlacementRuleService.EffectivePlacement(item.ItemId, declared);
            // As for other carried materials a missing stack limit (zero) means uncapped.
            return placement is
            {
                ItemKind: > 0, WorldClass: ItemWorldClass.Interchangeable, StackLimit: >= 0, IsTowerPotion: false,
                Destination.Space: BusinessInventorySpace.Consumable or BusinessInventorySpace.Material
                    or BusinessInventorySpace.Quest or BusinessInventorySpace.ExpertMaterial,
            } && ItemContainerAdmission.For(placement.Destination.Space).Matches(placement.AdmissionTraits)
                ? item : null;
        }
        // These modes are optional. A missing declaration cannot grant a ticket or authorize entry.
        catch (Exception error) when (error is IOException or InvalidDataException) { return null; }
    }

    public static IReadOnlyList<DungeonRequiredItem> CarriedCost(DungeonRequiredItem ticket) =>
        [ticket with { AllowSharedMaterial = false }];

    public async ValueTask RequireMatchAsync(int dungeonId, DungeonDefinition dungeon, CancellationToken ct)
    {
        if (dungeon.DungeonId != dungeonId || dungeon.EventRequiredItems.Count != 0
            || dungeon.RequiredItems is not [var declared] || declared != await ReadAsync(dungeonId, ct).ConfigureAwait(false))
            throw new InvalidDataException($"Dungeon {dungeonId} requires a single valid entry ticket matching its header.");
    }

    public async ValueTask<int> ItemIdAsync(int dungeonId, CancellationToken ct) =>
        (await ReadAsync(dungeonId, ct).ConfigureAwait(false))?.ItemId ?? 0;
}
