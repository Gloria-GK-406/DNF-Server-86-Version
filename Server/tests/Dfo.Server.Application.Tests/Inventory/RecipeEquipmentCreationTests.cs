using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class RecipeEquipmentCreationTests
{
    [SkippableTheory]
    [InlineData(10087140, 104000205, 45, 1, true)]
    [InlineData(10087141, 104000206, 45, 1, true)]
    [InlineData(10087628, 100050231, 28, 1, true)]
    [InlineData(5211, 27654, 45, 1, false)]
    [InlineData(2631000, 510013, 45, 0, false)]
    public async Task New_piece_keeps_template_state_and_identity_after_optional_unseal_and_reload(
        int drawing, int product, int durability, int sealFlag, bool magic)
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var f = new ShopFixture(s => s.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>(),
            useArchive: true);
        f.Sql($"UPDATE characters SET level=85,exp={f.ExperienceForLevel(85)} WHERE character_id=1");
        var plan = Assert.IsType<RecipePlan>(await f.Services.GetRequiredService<IRecipeContentSource>().GetAsync(drawing, default));
        // This test checks the successful grant and reload. The giant sword requires weapon Lv4.
        if (drawing == 2631000)
            f.Sql("INSERT INTO character_item_making_progress(character_id,category,points) VALUES(1,0,60)");
        await f.Seed(101, drawing, 1);
        var slot = 140;
        foreach (var cost in plan.Required)
        {
            if (AccountMaterialCatalog.ContainsItem(cost.ItemId)) await f.SeedShared(cost.ItemId, cost.Count);
            else await f.Seed(slot++, cost.ItemId, cost.Count, 3);
        }

        var result = await OpeningDomainTestDriver.Recipe(f, f.Session, new(BusinessInventorySpace.Consumable, 36), 1);
        Assert.Equal(0, f.Count(drawing));
        foreach (var cost in plan.Required)
            Assert.Equal(0, AccountMaterialCatalog.ContainsItem(cost.ItemId) ? f.SharedCount(cost.ItemId) : f.Count(cost.ItemId));
        var reward = Assert.Single(result.Inventory.Rewards);
        Assert.Equal(product, reward.ItemId);
        var piece = Assert.Single(result.Inventory.Updates, update => update.Core.ItemId == product);
        Assert.Equal(BusinessInventorySpace.CarriedEquipment, piece.Slot.Space);
        Assert.Equal(piece.Slot, reward.Slot);
        Assert.NotNull(piece.Identity);
        var core = piece.Core;
        Assert.False(core.IsPile);
        Assert.Equal(1, core.Count);
        Assert.Equal(durability, core.Durability);
        Assert.Equal(sealFlag, core.SealFlag);
        Assert.Equal(0, core.TradeRestriction);
        Assert.True(core.InstanceValue > 0);
        Assert.False(EquipmentQualitySeeds.IsFixed(core.InstanceValue));
        Assert.Equal(byte.MaxValue, core.RandomOptionChangedIndex);
        Assert.All(new[] { core.RandomOption0, core.RandomOption1, core.RandomOption2 }, option => Assert.Equal(0, option.Type));

        if (magic)
        {
            var changed = await TestGameplay.RunAsync(f.Services, async () =>
            {
                await using var tx = f.Services.GetRequiredService<DomainTransactionScope>().Begin();
                var unseal = await TestEffectFootprints.Run(f.Session, effects =>
                    f.Services.GetRequiredService<IEquipmentMagicSealDomainService>()
                        .UnsealAsync(f.Session, piece.Slot, null, effects, default));
                Assert.Equal(EquipmentMagicSealRejection.None, unseal.Rejection);
                await tx.CommitAsync(default);
                return unseal.Receipt!.UpdatedCore;
            });
            Assert.NotEqual(0, changed.RandomOption0.Type);
            Assert.Equal(core.InstanceValue, changed.InstanceValue);
            Assert.Equal(core.Attribute, changed.Attribute);
            Assert.Equal(core.SealFlag, changed.SealFlag);
            core = changed;
        }

        TestGameplay.Run(f.Services, () => f.Services.GetRequiredService<ICharacterContainerDomainService>().Clear(f.Session.CharacterId));
        f.Select(1);
        var bag = f.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
            .GetStore(f.Session.CharacterId, BusinessInventoryStoreKind.Item).GetContainer(piece.Slot.Space);
        var stored = await bag.GetAsync(piece.Slot.Index, default);
        Assert.NotNull(stored);
        Assert.Equal(piece.Identity, stored.ItemUid);
        Assert.Equal(core.ToCore(), stored.Snapshot.ToCore());
    }
}
