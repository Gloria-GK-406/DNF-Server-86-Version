using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class DungeonTicketArchiveTests
{
    [PvfFact]
    public async Task Clear_cube_is_a_shared_material_even_when_the_archive_says_material()
    {
        using var archive = new PvfArchiveProvider(new());
        var placements = new PvfItemPlacementDefinitionSource(archive);
        var raw = Assert.IsType<ItemPlacement>(await placements.GetAsync(3037, default));
        Assert.Equal(BusinessInventorySpace.Material, raw.Destination.Space);
        var effective = new ItemPlacementRuleService(placements, new PvfEquipmentSlotDefinitionSource(archive));
        Assert.Equal(BusinessInventorySpace.SharedMaterial,
            (await effective.PlacementForAsync(3037, default))!.Destination.Space);

        var tickets = new DungeonTicketRuleService(new ClearCubeHeader(), placements);
        Assert.Null(await tickets.ReadAsync(100, default));
        Assert.Equal(0, await tickets.ItemIdAsync(100, default));
    }

    private sealed class ClearCubeHeader : IDungeonAdmissionDefinitionSource
    {
        public ValueTask<DungeonAdmissionDefinition?> GetAdmissionAsync(int dungeonId, CancellationToken ct) =>
            ValueTask.FromResult<DungeonAdmissionDefinition?>(new(dungeonId, "synthetic.dgn", 1, false,
                null, false, [new(3037, 1, true)], [], true, 1));
    }
}
