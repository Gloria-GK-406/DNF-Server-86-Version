using CubeCost = Dfo.Server.Abstractions.Content.LimitedCubeCost;
using CubeDefinition = Dfo.Server.Abstractions.Content.LimitedCubeDefinition;
using DefinitionSource = Dfo.Server.Abstractions.Content.ILimitedCubeDefinitionSource;
using CubeResult = Dfo.Server.Abstractions.Content.LimitedCubeResult;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.LimitedCube;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Microsoft.Extensions.DependencyInjection;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class LimitedCubeDomainTests
{
    [SkippableFact]
    public async Task Bead_change_consumes_the_cube_and_shared_cost_and_replaces_the_target()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        using var shop = new ShopFixture(useArchive: true);
        const int cubeId = 10008649, targetId = 10008558;
        await shop.SeedCore(121, StackableItemCore.Create(3, cubeId, 2));
        await shop.SeedCore(65, StackableItemCore.Create(3, targetId, 1));
        await shop.SeedShared(3037, 10);

        var result = await Use(shop, new(BusinessInventorySpace.Material, 0),
            new(BusinessInventorySpace.Consumable, 0), targetId);

        Assert.Equal(LimitedCubeRejection.None, result.Rejection);
        Assert.NotNull(result.Receipt);
        Assert.Equal(1, shop.Count(result.Receipt!.ResultItemId));
        if (result.Receipt.ResultItemId != targetId) Assert.Equal(0, shop.Count(targetId));
        Assert.Equal(1, shop.Count(cubeId));
        Assert.Equal(0, shop.SharedCount(3037));
    }

    [Fact]
    public void Rule_service_decides_targets_and_draws_from_an_explicit_seed()
    {
        var rules = new LimitedCubeRuleService(TestRequired.Absent<DefinitionSource>());
        var definition = new CubeDefinition(1, [10, 20], [],
            [new CubeResult(100, 1, 1), new CubeResult(200, 1, 3)]);

        Assert.True(rules.AllowsTarget(definition, 20));
        Assert.False(rules.AllowsTarget(definition, 30));
        Assert.Equal(100, rules.Draw(definition, 0)!.ItemId);
        Assert.Equal(200, rules.Draw(definition, 1)!.ItemId);
        Assert.Equal(200, rules.Draw(definition, 3)!.ItemId);
        Assert.Null(rules.Draw(definition with { Results = [new CubeResult(100, 1, 0)] }, 0));
    }

    [SkippableFact]
    public async Task A_result_without_placement_refuses_without_consuming_anything()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int cubeId = 10008649, targetId = 10008558, missingResultId = 999_999_999;
        var definition = new CubeDefinition(cubeId, [targetId], [new CubeCost(3037, 10)],
            [new CubeResult(missingResultId, 1, 1)]);
        using var shop = new ShopFixture(
            services =>
            {
                services.AddSingleton<DefinitionSource>(new FixedDefinition(definition));
                services.AddSingleton<Dfo.Server.Abstractions.Content.IItemPlacementDefinitionSource>(sp =>
                    new MissingPlacement(sp.GetServices<Dfo.Server.Abstractions.Content.INpcShopDefinitionSource>().OfType<NpcShopTestContent>().Single()));
            }, useArchive: true);
        await shop.SeedCore(121, StackableItemCore.Create(3, cubeId, 1));
        await shop.SeedCore(65, StackableItemCore.Create(3, targetId, 1));
        await shop.SeedShared(3037, 10);

        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 1), 65, targetId, 121));

        var response = Assert.Single(shop.Sender.Messages.OfType<LimitedCubeResponse>());
        Assert.False(response.Success);
        Assert.Equal(0x17, response.ErrorCode);
        Assert.Equal(1, shop.Count(cubeId));
        Assert.Equal(10, shop.SharedCount(3037));
        Assert.Equal(1, shop.Count(targetId));
    }

    [SkippableFact]
    public async Task A_carried_cost_is_split_across_eligible_piles()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int cubeId = 10008649, targetId = 10008558, materialId = 3019;
        var definition = new CubeDefinition(cubeId, [targetId], [new CubeCost(materialId, 8)],
            [new CubeResult(targetId, 1, 1)]);
        using var shop = new ShopFixture(
            services => services.AddSingleton<DefinitionSource>(new FixedDefinition(definition)),
            useArchive: true);
        await shop.SeedCore(125, StackableItemCore.Create(3, cubeId, 2));
        await shop.SeedCore(65, StackableItemCore.Create(3, targetId, 1));
        await shop.SeedCore(121, StackableItemCore.Create(3, materialId, 5));
        await shop.SeedCore(122, StackableItemCore.Create(3, materialId, 5));

        var result = await Use(shop, new(BusinessInventorySpace.Material, 4),
            new(BusinessInventorySpace.Consumable, 0), targetId);

        Assert.Equal(LimitedCubeRejection.None, result.Rejection);
        Assert.Equal(1, shop.Count(cubeId));
        Assert.Equal(2, shop.Count(materialId));
        Assert.Equal(1, shop.Count(result.Receipt!.ResultItemId));
    }

    [SkippableFact]
    public async Task A_cross_container_result_is_refused_before_any_debit()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int cubeId = 10100245, targetId = 100331378, resultId = 10100251;
        var definition = new CubeDefinition(cubeId, [targetId], [new CubeCost(3037, 1)],
            [new CubeResult(resultId, 1, 1)]);
        using var shop = new ShopFixture(services =>
        {
            services.AddSingleton<DefinitionSource>(new FixedDefinition(definition));
            services.AddSingleton<Dfo.Server.Abstractions.Content.IItemPlacementDefinitionSource,
                PvfItemPlacementDefinitionSource>();
        }, useArchive: true);
        await shop.SeedCore(67, StackableItemCore.Create(3, cubeId, 1));
        await shop.SeedCore(12, StackableItemCore.Create(1, targetId, 1));
        await shop.SeedShared(3037, 1);

        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 1), 12, targetId, 67));

        var response = Assert.Single(shop.Sender.Messages.OfType<LimitedCubeResponse>());
        Assert.False(response.Success);
        Assert.Equal(0x17, response.ErrorCode);
        Assert.Equal(1, shop.Count(cubeId));
        Assert.Equal(1, shop.Count(targetId));
        Assert.Equal(1, shop.SharedCount(3037));
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_expired_cube_or_target_is_refused_without_any_debit(bool cubeExpired)
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int cubeId = 10008649, targetId = 10008558;
        using var shop = new ShopFixture(useArchive: true);
        var expired = checked((int)shop.Clock.GetUtcNow().AddSeconds(-1).ToUnixTimeSeconds());
        await shop.SeedCore(121, StackableItemCore.Create(3, cubeId, 1) with { ExpireTime = cubeExpired ? expired : 0 });
        await shop.SeedCore(65, StackableItemCore.Create(3, targetId, 1) with { ExpireTime = cubeExpired ? 0 : expired });
        await shop.SeedShared(3037, 10);

        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 1), 65, targetId, 121));

        var response = Assert.Single(shop.Sender.Messages.OfType<LimitedCubeResponse>());
        Assert.False(response.Success);
        Assert.Equal(0x13, response.ErrorCode);
        Assert.Equal(1, shop.Count(cubeId));
        Assert.Equal(1, shop.Count(targetId));
        Assert.Equal(10, shop.SharedCount(3037));
    }

    [SkippableFact]
    public async Task A_stacked_target_is_refused_without_any_debit()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int cubeId = 10008649, targetId = 10008558;
        using var shop = new ShopFixture(useArchive: true);
        await shop.SeedCore(121, StackableItemCore.Create(3, cubeId, 1));
        await shop.SeedCore(65, StackableItemCore.Create(3, targetId, 2));
        await shop.SeedShared(3037, 10);

        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 1), 65, targetId, 121));

        var response = Assert.Single(shop.Sender.Messages.OfType<LimitedCubeResponse>());
        Assert.False(response.Success);
        Assert.Equal(0x13, response.ErrorCode);
        Assert.Equal(1, shop.Count(cubeId));
        Assert.Equal(2, shop.Count(targetId));
        Assert.Equal(10, shop.SharedCount(3037));
    }

    [SkippableFact]
    public async Task Drawing_the_original_template_back_keeps_one_target()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int cubeId = 10008649, targetId = 10008558;
        var definition = new CubeDefinition(cubeId, [targetId], [new CubeCost(3037, 10)],
            [new CubeResult(targetId, 1, 1)]);
        using var shop = new ShopFixture(
            services => services.AddSingleton<DefinitionSource>(new FixedDefinition(definition)),
            useArchive: true);
        await shop.SeedCore(121, StackableItemCore.Create(3, cubeId, 1));
        await shop.SeedCore(65, StackableItemCore.Create(3, targetId, 1));
        await shop.SeedShared(3037, 10);

        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 1), 65, targetId, 121));

        var response = Assert.Single(shop.Sender.Messages.OfType<LimitedCubeResponse>());
        Assert.True(response.Success);
        Assert.Equal(targetId, response.ResultItemId);
        Assert.Equal(1, shop.Count(targetId));
        Assert.Equal(0, shop.Count(cubeId));
        Assert.Equal(0, shop.SharedCount(3037));
    }

    [SkippableTheory]
    [InlineData(10008558)]
    [InlineData(10008557)]
    public async Task A_pile_target_is_rebuilt_as_a_new_item_with_the_drawn_count(int resultId)
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int cubeId = 10008649, targetId = 10008558;
        const string coreUid = "SELECT core_uid FROM item_slots WHERE owner_scope='character' AND list_type=0 AND slot_index=65";
        var definition = new CubeDefinition(cubeId, [targetId], [new CubeCost(3037, 10)], [new CubeResult(resultId, 3, 1)]);
        using var shop = new ShopFixture(
            services => services.AddSingleton<DefinitionSource>(new FixedDefinition(definition)), useArchive: true);
        await shop.SeedCore(121, StackableItemCore.Create(3, cubeId, 2));
        // The fixture's placement declares every ordinary pile as kind 2.
        await shop.SeedCore(65, StackableItemCore.Create(2, targetId, 1) with
            { SealFlag = 1, TradeRestriction = 2, Attribute = 0x20 });
        await shop.SeedShared(3037, 10);
        var before = await ReadMainSlotFromStorage(shop, 65);
        var uid = shop.Scalar(coreUid);
        shop.Sql("CREATE TRIGGER reject_rebuild BEFORE INSERT ON item_slots WHEN NEW.list_type=0 AND NEW.slot_index=65 "
            + "BEGIN SELECT RAISE(ABORT, 'forced rebuild failure'); END;");

        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(async () => await EffectRequestTransport.Send(shop,
            new LimitedCubeRequest(new GameMessageMetadata(1, 0x0152, 0, 1), 65, targetId, 121)));
        Assert.Equal(before, await ReadMainSlotFromStorage(shop, 65));
        Assert.Equal(uid, shop.Scalar(coreUid));
        Assert.Equal(2, shop.Count(cubeId));
        Assert.Equal(10, shop.SharedCount(3037));

        shop.Sql("DROP TRIGGER reject_rebuild");
        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 2), 65, targetId, 121));
        var response = Assert.Single(shop.Sender.Messages.OfType<LimitedCubeResponse>());
        Assert.Equal((true, resultId, (short)3, false),
            (response.Success, response.ResultItemId, response.ResultValue, response.ResultIsEquipment));
        Assert.Equal(before! with { ItemId = resultId, Count = 3 }, await ReadMainSlotFromStorage(shop, 65));
        Assert.NotEqual(uid, shop.Scalar(coreUid));
        Assert.Equal(1, shop.Count(cubeId));
        Assert.Equal(0, shop.SharedCount(3037));
    }

    private sealed class MissingPlacement(Dfo.Server.Abstractions.Content.IItemPlacementDefinitionSource inner)
        : Dfo.Server.Abstractions.Content.IItemPlacementDefinitionSource
    {
        public ValueTask<Dfo.Server.Abstractions.Content.ItemPlacement?> GetAsync(int itemId, CancellationToken cancellationToken) =>
            itemId == 999_999_999
                ? ValueTask.FromResult<Dfo.Server.Abstractions.Content.ItemPlacement?>(null)
                : inner.GetAsync(itemId, cancellationToken);
    }

    private sealed class FixedDefinition(CubeDefinition definition) : DefinitionSource
    {
        public ValueTask<CubeDefinition?> FindAsync(int cubeItemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<CubeDefinition?>(cubeItemId == definition.CubeItemId ? definition : null);
    }

    [SkippableFact]
    public async Task Protocol_0x0152_returns_success_and_replaces_the_target()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        using var shop = new ShopFixture(useArchive: true);
        const int cubeId = 10008649, targetId = 10008558;
        await shop.SeedCore(121, StackableItemCore.Create(3, cubeId, 1));
        await shop.SeedCore(65, StackableItemCore.Create(3, targetId, 1));
        await shop.SeedShared(3037, 10);

        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 1), 65, targetId, 121));

        var response = Assert.Single(shop.Sender.Messages.OfType<LimitedCubeResponse>());
        Assert.True(response.Success);
        Assert.True(response.ResultItemId > 0);
        Assert.Equal(1, response.ResultValue);
        Assert.Equal(65, response.ResultSlotIndex);
        Assert.False(response.ResultIsEquipment);
        var body = LimitedCubePayloadCodec.Encode(response);
        Assert.Equal(12, body.Length);
        Assert.Equal(1, body[0]);
        Assert.Equal(response.ResultItemId, BitConverter.ToInt32(body, 1));
        Assert.Equal(1, BitConverter.ToInt16(body, 5));
        Assert.Equal(65, BitConverter.ToInt32(body, 7));
        Assert.Equal(0, body[11]);
        Assert.Equal(0, shop.Count(cubeId));
        Assert.Equal(1, shop.Count(response.ResultItemId));
        if (response.ResultItemId != targetId) Assert.Equal(0, shop.Count(targetId));
        Assert.Equal(0, shop.SharedCount(3037));
        Assert.Contains(shop.Sender.Messages, message => message is InventoryFullSnapshotMessage);
    }

    [SkippableTheory]
    [InlineData((byte)0, (byte)0)]
    [InlineData((byte)1, (byte)2)]
    public async Task Labor_day_2016_coupon_490700080_preserves_bead_trade_state_uid_and_persists(
        byte sealFlag, byte tradeRestriction)
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int couponId = 490700080, targetId = 400330076, beadCardId = 10008558;
        const byte enchantUpgrade = 2, attribute = 0x40; // reseal count 2 in top 3 bits
        const short titleSlot = 12, couponSlot = 65;
        using var shop = new ShopFixture(services =>
            services.AddSingleton<Dfo.Server.Abstractions.Content.IItemPlacementDefinitionSource,
                PvfItemPlacementDefinitionSource>(), useArchive: true);
        await shop.SeedCore(couponSlot, StackableItemCore.Create(2, couponId, 2));
        await shop.SeedCore(titleSlot, StackableItemCore.Create(1, targetId, 4242) with
        {
            EnchantCardId = beadCardId,
            EnchantUpgradeCount = enchantUpgrade,
            SealFlag = sealFlag,
            TradeRestriction = tradeRestriction,
            Attribute = attribute,
        });
        await shop.SeedShared(3037, 25);
        var originalUid = await ReadMainSlotUid(shop, titleSlot);

        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 1), titleSlot, targetId, couponSlot));

        var messages = shop.Sender.Messages;
        var snapshotIndex = messages.ToList().FindIndex(message => message is InventoryFullSnapshotMessage);
        var responseIndex = messages.ToList().FindIndex(message => message is LimitedCubeResponse);
        Assert.True(snapshotIndex >= 0 && responseIndex > snapshotIndex);

        var response = Assert.Single(messages.OfType<LimitedCubeResponse>());
        Assert.True(response.Success);
        Assert.Contains(response.ResultItemId, new[] { 400330076, 400330077, 400330078 });
        Assert.Equal(1, response.ResultValue);
        Assert.Equal(titleSlot, response.ResultSlotIndex);
        Assert.True(response.ResultIsEquipment);
        var encoded = LimitedCubePayloadCodec.Encode(response);
        Assert.Equal(12, encoded.Length);
        Assert.Equal(titleSlot, BitConverter.ToInt32(encoded, 7));
        Assert.Equal(1, encoded[11]);

        Assert.Equal(1, shop.Count(couponId));
        Assert.Equal(15, shop.SharedCount(3037));

        // Verify persisted title state directly from SQLite storage.
        var persisted = await ReadMainSlotFromStorage(shop, titleSlot);
        Assert.NotNull(persisted);
        Assert.Equal(response.ResultItemId, persisted!.ItemId);
        Assert.Equal(originalUid, persisted.ItemUid);
        Assert.Equal(beadCardId, persisted.EnchantCardId);
        Assert.Equal(enchantUpgrade, persisted.EnchantUpgradeCount);
        Assert.Equal(sealFlag, persisted.SealFlag);
        Assert.Equal(tradeRestriction, persisted.TradeRestriction);
        Assert.Equal(attribute, persisted.Attribute);
        Assert.Equal(4242, persisted.InstanceValue);
    }

    [SkippableFact]
    public async Task Labor_day_2016_coupon_490700080_refuses_insufficient_clear_cubes_invalid_target_and_locked_target_atomically()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int couponId = 490700080, validTitleId = 400330077, invalidTitleId = 400330031;
        const short titleSlot = 12, invalidTitleSlot = 13, lockedTitleSlot = 14, couponSlot = 65;
        using var shop = new ShopFixture(services =>
            services.AddSingleton<Dfo.Server.Abstractions.Content.IItemPlacementDefinitionSource,
                PvfItemPlacementDefinitionSource>(), useArchive: true);
        await shop.SeedCore(couponSlot, StackableItemCore.Create(2, couponId, 3));
        await shop.SeedCore(titleSlot, StackableItemCore.Create(1, validTitleId, 1));
        await shop.SeedCore(invalidTitleSlot, StackableItemCore.Create(1, invalidTitleId, 1));
        await shop.SeedCore(lockedTitleSlot, StackableItemCore.Create(1, validTitleId, 1) with { EquipmentLockId = 1 });
        await shop.SeedShared(3037, 9);

        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 1), titleSlot, validTitleId, couponSlot));
        var noMaterial = Assert.Single(shop.Sender.Messages.OfType<LimitedCubeResponse>());
        Assert.False(noMaterial.Success);
        Assert.Equal(0x11, noMaterial.ErrorCode);
        Assert.Equal(3, shop.Count(couponId));
        Assert.Equal(9, shop.SharedCount(3037));

        await shop.SeedShared(3037, 20);
        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 2), invalidTitleSlot, invalidTitleId, couponSlot));
        var wrongTarget = shop.Sender.Messages.OfType<LimitedCubeResponse>().Last();
        Assert.False(wrongTarget.Success);
        Assert.Equal(0x17, wrongTarget.ErrorCode);
        Assert.Equal(3, shop.Count(couponId));
        Assert.Equal(20, shop.SharedCount(3037));
        Assert.Equal(1, shop.Count(invalidTitleId));

        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 3), lockedTitleSlot, validTitleId, couponSlot));
        var locked = shop.Sender.Messages.OfType<LimitedCubeResponse>().Last();
        Assert.False(locked.Success);
        Assert.Equal(0x13, locked.ErrorCode);
        Assert.Equal(3, shop.Count(couponId));
        Assert.Equal(20, shop.SharedCount(3037));
    }

    [SkippableFact]
    public async Task Labor_day_2016_coupon_490700080_replayed_sequence_does_not_double_consume()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int couponId = 490700080, targetId = 400330078;
        const short titleSlot = 12, couponSlot = 65;
        using var shop = new ShopFixture(services =>
            services.AddSingleton<Dfo.Server.Abstractions.Content.IItemPlacementDefinitionSource,
                PvfItemPlacementDefinitionSource>(), useArchive: true);
        await shop.SeedCore(couponSlot, StackableItemCore.Create(2, couponId, 3));
        await shop.SeedCore(titleSlot, StackableItemCore.Create(1, targetId, 1));
        await shop.SeedShared(3037, 30);

        var request = new LimitedCubeRequest(new GameMessageMetadata(1, 0x0152, 0, 7), titleSlot, targetId, couponSlot);
        await EffectRequestTransport.Send(shop, request);
        await EffectRequestTransport.Send(shop, request);

        Assert.Equal(2, shop.Count(couponId));
        Assert.Equal(20, shop.SharedCount(3037));
    }

    private static async Task<ItemIdentity?> ReadMainSlotUid(ShopFixture shop, short mainSlot) =>
        (await ReadMainSlotFromStorage(shop, mainSlot))?.ItemUid;

    private static async Task<ItemSnapshot?> ReadMainSlotFromStorage(ShopFixture shop, short mainSlot) =>
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using var tx = scope.Begin();
            var session = shop.Services.GetRequiredService<IItemDomainStore>().SessionIn(scope.Current!);
            var item = await session.GetAsync(
                ContainerId.ForCharacter(shop.Session.CharacterId, InventoryContainerType.Main), mainSlot, default);
            return item?.Snapshot;
        });

    [SkippableFact]
    public async Task A_wrong_target_or_missing_cube_leaves_every_asset_alone()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        using var shop = new ShopFixture(useArchive: true);
        const int cubeId = 10008649, targetId = 10008558;
        await shop.SeedCore(121, StackableItemCore.Create(3, cubeId, 2));
        await shop.SeedCore(65, StackableItemCore.Create(3, targetId, 1));
        await shop.SeedShared(3037, 5);

        var wrong = await Use(shop, new(BusinessInventorySpace.Material, 0),
            new(BusinessInventorySpace.Consumable, 0), 1);
        Assert.Equal(LimitedCubeRejection.ItemUnavailable, wrong.Rejection);
        Assert.Equal(2, shop.Count(cubeId));
        Assert.Equal(5, shop.SharedCount(3037));
    }

    private static async ValueTask<LimitedCubeResult> Use(ShopFixture shop, BusinessSlot cube,
        BusinessSlot target, int targetItemId) =>
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using var transaction = scope.Begin();
            var result = await TestEffectFootprints.Run(shop.Session, footprint =>
                shop.Services.GetRequiredService<ILimitedCubeDomainService>().UseAsync(
                    shop.Session, cube, target, targetItemId, footprint, default));
            if (result.Rejection == LimitedCubeRejection.None) await transaction.CommitAsync(default);
            return result;
        });
}
