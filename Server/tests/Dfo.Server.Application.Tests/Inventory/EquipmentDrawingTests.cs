using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game.CompoundItem;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class EquipmentDrawingTests
{
    private static readonly BusinessSlot Piece = new(BusinessInventorySpace.CarriedEquipment, 0);
    private static readonly BusinessSlot Drawing = new(BusinessInventorySpace.Consumable, 36);

    [SkippableFact]
    public async Task Legacy_potions_and_fragments_charge_one_drawing_and_grant_the_declared_stack()
    {
        var ids = Enumerable.Range(5001, 21).Concat(Enumerable.Range(5024, 33));
        foreach (var batch in ids.Chunk(18))
        {
            using var f = Create(-1);
            foreach (var id in batch)
            {
                var plan = await f.Services.GetRequiredService<IRecipeCraftRuleService>().GetResultAsync(id, default);
                Assert.Null(plan.EquipmentChange);
                Assert.Null(plan.Chance);
                var product = Assert.Single(plan.Produced);
                var before = f.Count(product.ItemId);
                await Supply(f, id, plan.Required);
                var receipt = await Craft(f);
                Assert.Equal(product.ItemId, Assert.Single(receipt.Inventory.Rewards).ItemId);
                Assert.Equal(before + product.Count, f.Count(product.ItemId));
                AssertCharged(f, id, plan);
            }
        }
    }

    [SkippableFact]
    public async Task A_repeated_stack_must_be_fully_funded_before_conversion()
    {
        using var f = Create(1999);
        var (plan, pair, _) = await Seed(f, 5553);
        Assert.Equal(2, Assert.Single(plan.Required, x => x.ItemId == 3026).Count);
        var before = await Read(f);
        await Supply(f, 5553, plan.Required.Where(x => x.ItemId != pair.SourceItemId)
            .Select(x => x.ItemId == 3026 ? x with { Count = 1 } : x));
        var refusal = await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f));
        Assert.Equal(OpeningRejection.MissingMaterial, refusal.Reason);
        Assert.Equal(before.Snapshot, (await Read(f)).Snapshot);
        Assert.Equal(1, f.Count(5553));
        Assert.Equal(1, f.Count(3026));
        Assert.Equal(745, f.SharedCount(3037));
    }

    [SkippableTheory]
    [InlineData(5200, 10)]
    [InlineData(5250, 10)]
    [InlineData(5300, 10)]
    [InlineData(5500, 12)]
    [InlineData(5550, 9)]
    [InlineData(5600, 5)]
    [InlineData(5650, 4)]
    [InlineData(5700, 8)]
    [InlineData(5750, 6)]
    public async Task Legacy_upgrades_use_table_one_and_keep_the_instance(int first, int count)
    {
        using var f = Create(1999);
        foreach (var id in Enumerable.Range(first, count))
        {
            var (plan, pair, original) = await Seed(f, id, amplified: id % 2 != 0);
            Assert.True(plan.SingleAttempt);
            Assert.Null(plan.Chance);
            Assert.False(plan.EquipmentChange?.Tables?.Second);
            var uid = (await Read(f)).ItemUid;
            var receipt = await Craft(f);
            Assert.Equal(Piece, receipt.Upgraded);
            AssertCharged(f, id, plan);
            var result = await Read(f);
            Assert.Equal(uid, result.ItemUid);
            Assert.Equal(original with
            {
                ItemId = pair.OutputItemId, Attribute = 7, EnchantCardId = 0, EnchantUpgradeCount = 0,
                Durability = pair.OutputMaxDurability ?? original.Durability,
            }, result.Snapshot.ToCore());
        }
        var saved = await Read(f);
        TestGameplay.Run(f.Services, () => f.Services.GetRequiredService<ICharacterContainerDomainService>().Clear(f.Session.CharacterId));
        f.Select(1);
        Assert.Equal(saved.Snapshot, (await Read(f)).Snapshot);
    }

    private static void AssertCharged(ShopFixture f, int id, RecipePlan plan)
    {
        Assert.Equal(0, f.Count(id));
        foreach (var cost in plan.Required)
            Assert.Equal(0, AccountMaterialCatalog.ContainsItem(cost.ItemId) ? f.SharedCount(cost.ItemId) : f.Count(cost.ItemId));
    }

    [SkippableFact]
    public async Task All_seventeen_maintain_drawings_transform_the_same_piece_and_charge_only_recipe_inputs()
    {
        using var f = Create(-1);
        foreach (var id in Enumerable.Range(10006448, 5).Concat(Enumerable.Range(10095691, 6)).Concat(Enumerable.Range(10096047, 6)))
        {
            var (plan, pair, original) = await Seed(f, id);
            var change = Assert.IsType<RecipeEquipmentChange>(plan.EquipmentChange);
            Assert.Null(change.Tables);
            Assert.Equal(id is 10006451 or 10006452 ? 0 : id <= 10006450 ? 1 : 8, change.MakingLevel);
            Assert.Equal(id <= 10006452 ? 1 : 5, plan.Required.Length);
            var before = await Read(f);
            await EffectRequestTransport.Send(f, new CompoundItemRequest(
                new GameMessageMetadata(1, 0x19, 0, EffectRequestTransport.FreshSequence(f)), 101, 0, 1));
            var receipt = Assert.IsType<RecipeCraftReceipt>(f.Sender.Messages.OfType<CompoundItemResponse>().Last().Receipt);
            if (change.MakingCategory is null) Assert.Null(receipt.ItemMaking);
            else Assert.InRange((int)Assert.IsType<ItemMakingChange>(receipt.ItemMaking).Gain, 1, 3);
            Assert.Equal(Piece, receipt.Upgraded);
            Assert.Contains(Piece, receipt.Inventory.Replaced);
            Assert.Equal(pair.OutputItemId, Assert.Single(receipt.Inventory.Rewards).ItemId);
            Assert.Equal(plan.Required.Length, receipt.Consumed.Length);
            Assert.Equal(0, f.Count(id));
            foreach (var cost in plan.Required)
                Assert.Equal(0, AccountMaterialCatalog.TryGetSlotIndex(cost.ItemId, out _) ? f.SharedCount(cost.ItemId) : f.Count(cost.ItemId));
            Assert.Equal(100000, f.Gold);
            Assert.Equal(before.ItemUid, (await Read(f)).ItemUid);
            Assert.Equal(original with { ItemId = pair.OutputItemId }, (await Read(f)).Snapshot.ToCore());
        }
        var last = await Read(f);
        TestGameplay.Run(f.Services, () => f.Services.GetRequiredService<ICharacterContainerDomainService>().Clear(f.Session.CharacterId));
        f.Select(1);
        Assert.Equal(last.Snapshot, (await Read(f)).Snapshot);
    }

    [SkippableTheory]
    [InlineData(10093316, 3499, false, 7)]
    [InlineData(10093316, 3500, false, 8)]
    [InlineData(10093316, 3000, true, 8)]
    [InlineData(2651000, 9999, false, 11)]
    [InlineData(2647000, 2000, false, 8)]
    [InlineData(2647008, 1999, true, 7)]
    [InlineData(2652000, 3000, false, 7)]
    public async Task Adjustment_uses_the_input_level_and_preserves_amplification_stats(int id, int roll, bool amplified, int level)
    {
        using var f = Create(roll);
        var (plan, pair, original) = await Seed(f, id, amplified, forge: id == 2651000 ? (byte)5 : (byte)0);
        Assert.Equal(id is not (2647000 or 2647008), plan.EquipmentChange!.Tables!.Second);
        Assert.Equal(id == 2651000, plan.EquipmentChange.RemovesForging);
        var receipt = await Craft(f);
        Assert.Equal(Piece, receipt.Upgraded);
        Assert.Equal(0, f.Count(id));
        Assert.Equal(original with
        {
            ItemId = pair.OutputItemId, Attribute = (byte)level, EnchantCardId = 0, EnchantUpgradeCount = 0,
            GenuineUpgrade = 0, Durability = pair.OutputMaxDurability ?? original.Durability,
        }, (await Read(f)).Snapshot.ToCore());
    }

    [SkippableFact]
    public async Task Legacy_armor_drawings_use_the_first_table_and_honor_the_job_restriction()
    {
        using var f = Create(1999);
        foreach (var id in Enumerable.Range(2683677, 20).Concat(Enumerable.Range(10003852, 5))
            .Concat(Enumerable.Range(10004141, 10)).Concat(Enumerable.Range(10005219, 25)))
        {
            var (plan, pair, piece) = await Seed(f, id);
            Assert.False(plan.EquipmentChange!.Tables!.Second);
            Assert.Single(plan.Required);
            await Craft(f);
            Assert.Equal(0, f.Count(id));
            Assert.Equal(piece with
            {
                ItemId = pair.OutputItemId, Attribute = 7, EnchantCardId = 0, EnchantUpgradeCount = 0,
                Durability = pair.OutputMaxDurability ?? piece.Durability,
            }, (await Read(f)).Snapshot.ToCore());
        }
        f.Sql("UPDATE characters SET job=0 WHERE character_id=1");
        await Seed(f, 10004141);
        Assert.Equal(OpeningRejection.ItemUnusable, (await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f))).Reason);
        Assert.Equal(1, f.Count(10004141));
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_conversion_cannot_transfer_or_erase_magic_options(bool pending)
    {
        using var f = Create(0);
        var (_, pair, piece) = await Seed(f, 2651000, amplified: false);
        Assert.Equal(101030266, pair.SourceItemId);
        await f.SeedCore(9, pending ? piece with { RandomOptionChangedIndex = 1, RandomOptionChangeState = 1 }
            : piece with { RandomOption0 = new(1, 2, 3) });
        var before = await Read(f);
        var refused = await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f));
        Assert.Equal(OpeningRejection.ItemUnusable, refused.Reason);
        Assert.Equal(before.Snapshot, (await Read(f)).Snapshot);
        Assert.Equal(1, f.Count(2651000));
        Assert.Equal(525, f.Count(3167));
        Assert.Equal(0, f.Count(pair.OutputItemId));
    }

    [SkippableTheory]
    [InlineData("ambiguous", OpeningRejection.InvalidChoice)]
    [InlineData("locked", OpeningRejection.ItemUnusable)]
    [InlineData("expired", OpeningRejection.ItemUnusable)]
    [InlineData("missing", OpeningRejection.MissingMaterial)]
    [InlineData("forge", OpeningRejection.ItemUnusable)]
    [InlineData("unmapped", OpeningRejection.UnsupportedContent)]
    [InlineData("batch", OpeningRejection.InvalidRequest)]
    [InlineData("level", OpeningRejection.ItemUnusable)]
    public async Task Refusal_keeps_the_piece_drawing_and_shared_materials(string reason, OpeningRejection rejection)
    {
        using var f = Create(0);
        var id = reason is "forge" or "unmapped" ? 10093316 : 10096050;
        var (_, _, piece) = await Seed(f, id);
        if (reason == "ambiguous") await f.SeedCore(10, piece);
        if (reason == "missing") await f.SeedShared(3262, 4999);
        if (reason == "level") f.Sql($"UPDATE characters SET level=83,exp={f.ExperienceForLevel(83)} WHERE character_id=1");
        if (reason == "locked") await f.SeedCore(9, piece with { EquipmentLockId = 1 });
        if (reason == "expired") await f.SeedCore(9, piece with { ExpireTime = 1 });
        if (reason == "forge") await f.SeedCore(9, piece with { GenuineUpgrade = 2 });
        if (reason == "unmapped") await f.SeedCore(9, piece with { Attribute = 31 });
        var before = await Read(f);
        var refused = await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f, reason == "batch" ? 2 : 1));
        Assert.Equal(rejection, refused.Reason);
        Assert.Equal(before.Snapshot, (await Read(f)).Snapshot);
        Assert.Equal(1, f.Count(id));
        Assert.Equal(id == 10093316 ? 0 : reason == "missing" ? 4999 : 5000, f.SharedCount(3262));
    }

    private static ShopFixture Create(int roll)
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        var f = new ShopFixture(s =>
        {
            s.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>();
            s.AddSingleton<IRecipeChanceRollSource>(new FixedRoll(roll));
        }, useArchive: true);
        f.Sql($"UPDATE characters SET level=86,exp={f.ExperienceForLevel(86)} WHERE character_id=1");
        return f;
    }

    private static async Task<(RecipePlan Plan, RecipeEquipmentUpgrade Pair, InventoryItemCoreState Piece)> Seed(
        ShopFixture f, int id, bool amplified = true, byte forge = 0)
    {
        var rules = f.Services.GetRequiredService<IRecipeCraftRuleService>();
        var plan = await rules.GetResultAsync(id, default);
        var pair = await rules.EquipmentUpgradeAsync(plan, default);
        var piece = StackableItemCore.Create(1, pair.SourceItemId, 1234) with
        {
            Attribute = 10, AmplifyType = amplified ? (byte)2 : (byte)0, AmplifyValue = amplified ? (ushort)15 : (ushort)0,
            EnchantCardId = 567, EnchantUpgradeCount = 1, Durability = pair.SourceMaxDurability ?? 0, GenuineUpgrade = forge,
        };
        await f.SeedCore(9, piece);
        await Supply(f, id, plan.Required.Where(c => c.ItemId != pair.SourceItemId));
        return (plan, pair, piece);
    }

    private static async Task Supply(ShopFixture f, int id, IEnumerable<RecipeAmount> materials)
    {
        await f.Seed(101, id, 1);
        var index = 0;
        foreach (var cost in materials)
        {
            if (AccountMaterialCatalog.TryGetSlotIndex(cost.ItemId, out _))
                await f.SeedShared(cost.ItemId, cost.Count);
            else
            {
                var placement = await f.Services.GetRequiredService<IItemPlacementDefinitionSource>().GetAsync(cost.ItemId, default);
                Assert.NotNull(placement);
                var slot = A21InventoryLayout.ToGameSlot(new(placement.Destination.Space, index++));
                await f.Seed(slot.Index, cost.ItemId, cost.Count, placement.ItemKind);
            }
        }
    }

    private static async Task<ItemReference> Read(ShopFixture f) =>
        (await f.Services.GetRequiredService<IBusinessInventorySlotDomainService>().Get(f.Session.CharacterId, Piece)
            .Container.GetAsync(Piece.Index, default))!;

    private static Task<RecipeCraftReceipt> Craft(ShopFixture f, int count = 1) =>
        OpeningDomainTestDriver.Recipe(f, f.Session, Drawing, count);

    private sealed class FixedRoll(int roll) : IRecipeChanceRollSource
    {
        public int Next() => roll < 0 ? throw new InvalidOperationException("Unexpected drawing roll.") : roll;
    }
}
