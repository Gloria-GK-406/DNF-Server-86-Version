using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfTowerPotionPlacementTests
{
    [SkippableFact]
    public async Task Stock_tower_consumables_are_isolated_from_real_estate_tokens_with_the_same_instant_type()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var rules = Placements(provider);
        await AssertTower(rules, 6515, ItemTraits.Material);
        foreach (var id in Enumerable.Range(6516, 10))
            await AssertTower(rules, id, ItemTraits.Consumable);
        foreach (var id in new[] { 10148309, 10148310, 10148311, 10148312, 10148313, 10148314, 490001782 })
            await AssertOrdinary(rules, id);
    }

    [Fact]
    public async Task New_ids_can_enter_the_tower_but_a_reused_potion_number_cannot_grant_access()
    {
        using var archive = new Archive();
        var rules = Placements(archive.Provider);
        await AssertTower(rules, 910001, ItemTraits.Consumable);
        await AssertTower(rules, 910002, ItemTraits.Consumable);
        await AssertTower(rules, 910003, ItemTraits.Consumable);
        await AssertOrdinary(rules, 6521);
        var otherCube = await rules.PlacementForAsync(910004, default);
        Assert.NotNull(otherCube);
        Assert.Equal(BusinessInventorySpace.Material, otherCube.Destination.Space);
        Assert.False(otherCube.AdmissionTraits.HasFlag(ItemTraits.Tower));
    }

    [Theory]
    [InlineData("action")]
    [InlineData("summon")]
    [InlineData("restricted-dungeon")]
    [InlineData("stat-effect")]
    [InlineData("points")]
    [InlineData("use-packet")]
    [InlineData("server-effect")]
    [InlineData("nested")]
    [InlineData("subtype")]
    [InlineData("empty")]
    [InlineData("malformed")]
    [InlineData("conflict")]
    [InlineData("equipment")]
    public async Task A_potion_requires_one_unambiguous_native_effect(string defect)
    {
        using var archive = new Archive(defect);
        await AssertOrdinary(Placements(archive.Provider), 910001);
    }

    private static ItemPlacementRuleService Placements(PvfArchiveProvider provider) =>
        new(new PvfItemPlacementDefinitionSource(provider), new PvfEquipmentSlotDefinitionSource(provider));

    private static async Task AssertTower(ItemPlacementRuleService rules, int id, ItemTraits category)
    {
        var placement = await rules.PlacementForAsync(id, default);
        Assert.NotNull(placement);
        Assert.Equal(new BusinessSlotRange(BusinessInventorySpace.TowerQuickSlot, 0, 5), placement.Destination);
        Assert.Equal(category | ItemTraits.Tower, placement.AdmissionTraits);
        if (category == ItemTraits.Consumable) Assert.Equal(category, placement.Traits);
        var slots = new ItemSlotRuleService();
        Assert.True(slots.CanOccupySlot(new(BusinessInventorySpace.TowerQuickSlot, 5), placement));
        Assert.False(slots.CanOccupySlot(new(BusinessInventorySpace.TowerQuickSlot, 6), placement));
        foreach (var space in new[] { BusinessInventorySpace.Material, BusinessInventorySpace.Consumable,
            BusinessInventorySpace.QuickSlot, BusinessInventorySpace.PersonalCargo, BusinessInventorySpace.AccountCargo })
        {
            var viewed = await rules.PlacementForAsync(id, space, default);
            Assert.NotNull(viewed);
            Assert.False(slots.CanOccupySlot(new(space, 0), viewed));
        }
    }

    private static async Task AssertOrdinary(ItemPlacementRuleService rules, int id)
    {
        var placement = await rules.PlacementForAsync(id, default);
        Assert.NotNull(placement);
        Assert.Equal(ItemTraits.Consumable, placement.AdmissionTraits);
        Assert.Equal(BusinessInventorySpace.Consumable, placement.Destination.Space);
        Assert.False(new ItemSlotRuleService().CanOccupySlot(new(BusinessInventorySpace.TowerQuickSlot, 0), placement));
    }

    private sealed class Archive : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"pvf-tower-placement-{Guid.NewGuid():N}.pvf");
        public PvfArchiveProvider Provider { get; }

        public Archive(string? defect = null)
        {
            var builder = new PvfArchiveBuilder();
            builder.AddScript("equipment", "equipment.lst").Int(defect == "equipment" ? 910001 : 10).Quoted("same.equ").End();
            builder.AddScript("stackable", "stackable.lst").Int(910001).Quoted("hp.stk").Int(910002).Quoted("mp.stk")
                .Int(910003).Quoted("haste.stk").Int(910004).Quoted("cube.stk").Int(6521).Quoted("changed.stk").End();
            var hp = builder.AddScript("stackable", "hp.stk").Tag("[stackable type]")
                .Quoted("[waste instant item]").Int(defect == "subtype" ? 0 : 1);
            if (defect == "nested") hp.Tag("[conditional]");
            if (defect == "malformed") hp.Tag("[hp recovery]").Quoted("%");
            else if (defect != "empty") hp.Tag("[hp recovery]").Quoted("%").Int(42).Int(1000).Quoted("myself");
            switch (defect)
            {
                case "nested": hp.Tag("[/conditional]"); break;
                case "action": hp.Tag("[action type]").Quoted("[real estate item]").Int(2); break;
                case "points": hp.Tag("[real estate point]").Int(100); break;
                case "summon": hp.Tag("[summon apc]").Int(1); break;
                case "restricted-dungeon": hp.Tag("[exclusive dungeon]").Int(100); break;
                case "stat-effect": hp.Tag("[stat change]").Quoted("strength").Int(15); break;
                case "use-packet": hp.Tag("[use action packet]").Int(1); break;
                case "server-effect": hp.Tag("[server revive coin]").Int(2); break;
                case "conflict": hp.Tag("[appendage group]").Int(-1); break;
            }
            hp.End();
            builder.AddScript("stackable", "mp.stk").Tag("[stackable type]").Quoted("[waste instant item]").Int(1)
                .Tag("[mp recovery]").Quoted("%").Int(25).Int(1000).Quoted("myself").End();
            builder.AddScript("stackable", "haste.stk").Tag("[stackable type]").Quoted("[waste instant item]").Int(1)
                .Tag("[appendage group]").Int(-1).End();
            builder.AddScript("stackable", "cube.stk").Tag("[stackable type]").Quoted("[material instant item]").Int(2).End();
            builder.AddScript("stackable", "changed.stk").Tag("[stackable type]").Quoted("[waste]").Int(1)
                .Tag("[hp recovery]").Quoted("%").Int(35).Int(1000).Quoted("myself").End();
            File.WriteAllBytes(path, builder.Build());
            Provider = new(new PvfContentOptions { ArchivePath = path });
        }

        public void Dispose()
        {
            Provider.Dispose();
            File.Delete(path);
        }
    }
}
