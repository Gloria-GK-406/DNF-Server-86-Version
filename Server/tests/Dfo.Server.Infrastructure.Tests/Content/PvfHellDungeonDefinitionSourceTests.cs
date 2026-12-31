using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfHellDungeonDefinitionSourceTests
{
    [SkippableFact]
    public async Task Friendship_hell_coin_is_a_spendable_material()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var placement = await new PvfItemPlacementDefinitionSource(provider).GetAsync(490000707, default);
        Assert.NotNull(placement);
        Assert.Equal(ItemWorldClass.Interchangeable, placement.WorldClass);
        Assert.Equal(BusinessInventorySpace.Material, placement.Destination.Space);
        Assert.True(placement.StackLimit >= 8);
    }

    [SkippableTheory]
    [InlineData(77, 4391, 3330)]
    [InlineData(190, 2002, 3330)]
    public async Task Supported_areas_expose_quests_tickets_and_valid_room_groups(int id, int quest, int ticket)
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfHellDungeonDefinitionSource(provider);
        var rules = await source.GetAsync(id, default);
        Assert.NotNull(rules);
        Assert.True(rules.Enabled);
        Assert.Contains(quest, rules.RequiredQuestIds);
        Assert.Contains(ticket, rules.TicketIds);
        Assert.NotEmpty(rules.Rooms);
        var party = await source.GetPartyAsync(default);
        Assert.Contains(party.ManualDifficulties, x => x.Weight > 0);
        foreach (var room in rules.Rooms.Values)
        {
            Assert.NotEmpty(room.Groups);
            Assert.All(room.Groups, x => Assert.Contains(party.Groups, group => group.Index == x.GroupIndex));
            Assert.NotNull(await new PvfDungeonMapDefinitionSource(provider).GetAsync(room.MapId, default));
        }
    }

    [SkippableFact]
    public async Task Selection_and_admission_share_the_same_access_requirements_even_for_retired_quests()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfHellDungeonDefinitionSource(provider);
        foreach (var (worldMap, dungeon, quest) in new[]
        {
            (12, 80, 2613), (15, 86, 2622), (17, 77, 4391),
            (19, 101, 4539), (21, 240, 2610), (32, 190, 2002)
        })
        {
            var required = await source.AccessQuestsAsync(worldMap, default);
            Assert.Equal(new[] { quest }, required);
            Assert.Equal(required, (await source.GetAsync(dungeon, default))!.RequiredQuestIds);
        }
        Assert.Empty(await source.AccessQuestsAsync(31, default));
        Assert.Empty(await source.AccessQuestsAsync(-1, default));
    }

    [SkippableFact]
    public async Task Tutorial_has_no_manual_hell_and_watchtower_uses_declared_seal_room()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfHellDungeonDefinitionSource(provider);
        Assert.Null(await source.GetAsync(10000, default));
        var rules = await source.GetAsync(190, default);
        Assert.NotNull(rules);
        Assert.Equal(60078, rules.Rooms[0].MapId);
        Assert.Equal(new MazeCell(3, 3), rules.Rooms[0].Cell);
    }
}
