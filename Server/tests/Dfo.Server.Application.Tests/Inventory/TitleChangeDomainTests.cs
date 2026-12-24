using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.TitleChange;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class TitleChangeDomainTests
{
    [Fact]
    public void Rule_service_selects_branch_and_weighted_outcome_from_explicit_seeds()
    {
        var rules = new TitleChangeRuleService(TestRequired.Absent<ITitleChangeDefinitionSource>());
        var definition = new TitleChangeDefinition(10007724, [
            new TitleChangeTargetDefinition(400330031, 10_000,
                [new TitleChangeWeightedResult(400330032, 98), new TitleChangeWeightedResult(400330033, 1), new TitleChangeWeightedResult(400330034, 1)],
                [new TitleChangeWeightedResult(400330033, 100)]),
            new TitleChangeTargetDefinition(400330032, 0,
                [new TitleChangeWeightedResult(400330031, 100)],
                [new TitleChangeWeightedResult(400330034, 100)]),
            new TitleChangeTargetDefinition(400330033, 5_000,
                [new TitleChangeWeightedResult(400330034, 100)],
                [new TitleChangeWeightedResult(400330031, 100)]),
        ]);

        // 10000 always selects the success branch and uses itemSeed across weights 98 / 1 / 1.
        Assert.Equal(new TitleChangeOutcome(400330032, true), rules.Draw(definition, 400330031, 9_999, 0));
        Assert.Equal(new TitleChangeOutcome(400330032, true), rules.Draw(definition, 400330031, 0, 97));
        Assert.Equal(new TitleChangeOutcome(400330033, true), rules.Draw(definition, 400330031, 0, 98));
        Assert.Equal(new TitleChangeOutcome(400330034, true), rules.Draw(definition, 400330031, 0, 99));
        Assert.Equal(new TitleChangeOutcome(400330034, true), rules.Draw(definition, 400330031, -1, -99));

        // 0 always selects the failure branch (e.g. 10007725 华丽的绣线).
        Assert.Equal(new TitleChangeOutcome(400330034, false), rules.Draw(definition, 400330032, 0, 0));

        // Partial 5000 selects success for branchSeed % 10000 < 5000 and failure otherwise.
        Assert.Equal(new TitleChangeOutcome(400330034, true), rules.Draw(definition, 400330033, 4_999, 0));
        Assert.Equal(new TitleChangeOutcome(400330031, false), rules.Draw(definition, 400330033, 5_000, 0));

        // Unknown target returns null.
        Assert.Null(rules.Draw(definition, 400330076, 0, 0));
    }

    [SkippableTheory]
    [InlineData(10007724, 400330031, true, (byte)0, (byte)0)]
    [InlineData(10007725, 400330031, false, (byte)1, (byte)2)]
    public async Task Protocol_0x03B0_changes_title_preserves_bead_trade_state_uid_and_persists(
        int sourceId, int targetId, bool expectedSuccessBranch, byte sealFlag, byte tradeRestriction)
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int beadCardId = 10008558;
        const byte enchantUpgrade = 1, attribute = 0x20;
        const short sourceSlot = 121, titleSlot = 12;
        using var shop = new ShopFixture(services =>
            services.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>(), useArchive: true);
        await shop.SeedCore(sourceSlot, StackableItemCore.Create(3, sourceId, 2));
        await shop.SeedCore(titleSlot, StackableItemCore.Create(1, targetId, 777) with
        {
            EnchantCardId = beadCardId,
            EnchantUpgradeCount = enchantUpgrade,
            SealFlag = sealFlag,
            TradeRestriction = tradeRestriction,
            Attribute = attribute,
        });
        var originalUid = (await ReadMainSlotFromStorage(shop, titleSlot))?.ItemUid;
        Assert.NotNull(originalUid);

        await EffectRequestTransport.Send(shop, new TitleChangeRequest(
            new GameMessageMetadata(1, 0x03B0, 0, 1), sourceSlot, titleSlot));

        var messages = shop.Sender.Messages;
        var snapshotIndex = messages.ToList().FindIndex(message => message is InventoryFullSnapshotMessage);
        var responseIndex = messages.ToList().FindIndex(message => message is TitleChangeResponse);
        Assert.True(snapshotIndex >= 0 && responseIndex > snapshotIndex);

        var response = Assert.Single(messages.OfType<TitleChangeResponse>());
        Assert.True(response.Success);
        Assert.Equal(expectedSuccessBranch, response.IsSuccessBranch);
        Assert.Equal(sourceId, response.SourceItemId);
        if (sourceId == 10007725)
            Assert.Equal(400330033, response.ResultItemId);
        else
            Assert.Contains(response.ResultItemId, new[] { 400330032, 400330033, 400330034 });

        var encoded = TitleChangePayloadCodec.Encode(response);
        Assert.Equal(10, encoded.Length);
        Assert.Equal(1, encoded[0]);
        Assert.Equal(expectedSuccessBranch ? 1 : 0, encoded[1]);
        Assert.Equal(response.ResultItemId, BitConverter.ToInt32(encoded, 2));
        Assert.Equal(sourceId, BitConverter.ToInt32(encoded, 6));

        Assert.Equal(1, shop.Count(sourceId));

        var persisted = await ReadMainSlotFromStorage(shop, titleSlot);
        Assert.NotNull(persisted);
        Assert.Equal(response.ResultItemId, persisted!.ItemId);
        Assert.Equal(originalUid, persisted.ItemUid);
        Assert.Equal(beadCardId, persisted.EnchantCardId);
        Assert.Equal(enchantUpgrade, persisted.EnchantUpgradeCount);
        Assert.Equal(sealFlag, persisted.SealFlag);
        Assert.Equal(tradeRestriction, persisted.TradeRestriction);
        Assert.Equal(attribute, persisted.Attribute);
        Assert.Equal(777, persisted.InstanceValue);
    }

    [SkippableFact]
    public async Task Protocol_0x03B0_refuses_invalid_target_locked_expired_and_malformed_requests_atomically()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int sourceId = 10007724, validTitleId = 400330031, wrongTitleId = 400330076;
        const short sourceSlot = 121, wrongTitleSlot = 12, lockedTitleSlot = 13, expiredTitleSlot = 14;
        using var shop = new ShopFixture(services =>
            services.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>(), useArchive: true);
        var expired = checked((int)shop.Clock.GetUtcNow().AddSeconds(-1).ToUnixTimeSeconds());
        await shop.SeedCore(sourceSlot, StackableItemCore.Create(3, sourceId, 3));
        await shop.SeedCore(wrongTitleSlot, StackableItemCore.Create(1, wrongTitleId, 1));
        await shop.SeedCore(lockedTitleSlot, StackableItemCore.Create(1, validTitleId, 1) with { EquipmentLockId = 1 });
        await shop.SeedCore(expiredTitleSlot, StackableItemCore.Create(1, validTitleId, 1) with { ExpireTime = expired });

        // Unsupported target title -> 0x11, nothing consumed.
        await EffectRequestTransport.Send(shop, new TitleChangeRequest(
            new GameMessageMetadata(1, 0x03B0, 0, 1), sourceSlot, wrongTitleSlot));
        var wrong = Assert.Single(shop.Sender.Messages.OfType<TitleChangeResponse>());
        Assert.False(wrong.Success);
        Assert.Equal(0x11, wrong.ErrorCode);
        Assert.Equal(3, shop.Count(sourceId));
        Assert.Equal(1, shop.Count(wrongTitleId));

        // Locked target title -> 0x13, nothing consumed.
        await EffectRequestTransport.Send(shop, new TitleChangeRequest(
            new GameMessageMetadata(1, 0x03B0, 0, 2), sourceSlot, lockedTitleSlot));
        var locked = shop.Sender.Messages.OfType<TitleChangeResponse>().Last();
        Assert.False(locked.Success);
        Assert.Equal(0x13, locked.ErrorCode);
        Assert.Equal(3, shop.Count(sourceId));

        // Expired target title -> 0x13, nothing consumed.
        await EffectRequestTransport.Send(shop, new TitleChangeRequest(
            new GameMessageMetadata(1, 0x03B0, 0, 3), sourceSlot, expiredTitleSlot));
        var expiredReply = shop.Sender.Messages.OfType<TitleChangeResponse>().Last();
        Assert.False(expiredReply.Success);
        Assert.Equal(0x13, expiredReply.ErrorCode);
        Assert.Equal(3, shop.Count(sourceId));

        // Truncated wire body (2 bytes instead of 4) -> 0x13, nothing consumed.
        await EffectRequestTransport.SendRaw(shop, new GameMessageMetadata(1, 0x03B0, 0, 4), [0x79, 0x00]);
        var malformed = shop.Sender.Messages.OfType<TitleChangeResponse>().Last();
        Assert.False(malformed.Success);
        Assert.Equal(0x13, malformed.ErrorCode);
        Assert.Equal(3, shop.Count(sourceId));

        // Virtual slot (Main/0 gold) -> 0x13, nothing consumed.
        await EffectRequestTransport.Send(shop, new TitleChangeRequest(
            new GameMessageMetadata(1, 0x03B0, 0, 5), sourceSlot, 0));
        var virtualSlot = shop.Sender.Messages.OfType<TitleChangeResponse>().Last();
        Assert.False(virtualSlot.Success);
        Assert.Equal(0x13, virtualSlot.ErrorCode);
        Assert.Equal(3, shop.Count(sourceId));
    }

    [SkippableFact]
    public async Task Protocol_0x03B0_missing_result_placement_refuses_before_debit()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int sourceId = 10007724, targetId = 400330031, missingResultId = 999_999_999;
        var definition = new TitleChangeDefinition(sourceId, [
            new TitleChangeTargetDefinition(targetId, 10_000, [new TitleChangeWeightedResult(missingResultId, 100)], []),
        ]);
        using var shop = new ShopFixture(services =>
        {
            services.AddSingleton<ITitleChangeDefinitionSource>(new FixedTitleChangeDefinition(definition));
            services.AddSingleton<PvfItemPlacementDefinitionSource>();
            services.AddSingleton<IItemPlacementDefinitionSource>(sp =>
                new MissingPlacement(sp.GetRequiredService<PvfItemPlacementDefinitionSource>()));
        }, useArchive: true);
        await shop.SeedCore(121, StackableItemCore.Create(3, sourceId, 1));
        await shop.SeedCore(12, StackableItemCore.Create(1, targetId, 1));

        await EffectRequestTransport.Send(shop, new TitleChangeRequest(
            new GameMessageMetadata(1, 0x03B0, 0, 1), 121, 12));

        var response = Assert.Single(shop.Sender.Messages.OfType<TitleChangeResponse>());
        Assert.False(response.Success);
        Assert.Equal(0x11, response.ErrorCode);
        Assert.Equal(1, shop.Count(sourceId));
        Assert.Equal(1, shop.Count(targetId));
    }

    [SkippableFact]
    public async Task Protocol_0x03B0_replayed_sequence_does_not_double_consume()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        const int sourceId = 10007725, targetId = 400330031;
        using var shop = new ShopFixture(services =>
            services.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>(), useArchive: true);
        await shop.SeedCore(121, StackableItemCore.Create(3, sourceId, 3));
        await shop.SeedCore(12, StackableItemCore.Create(1, targetId, 1));

        var request = new TitleChangeRequest(new GameMessageMetadata(1, 0x03B0, 0, 9), 121, 12);
        await EffectRequestTransport.Send(shop, request);
        await EffectRequestTransport.Send(shop, request);

        Assert.Equal(2, shop.Count(sourceId));
        var persisted = await ReadMainSlotFromStorage(shop, 12);
        Assert.NotNull(persisted);
        Assert.Equal(400330033, persisted!.ItemId);
    }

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

    private sealed class FixedTitleChangeDefinition(TitleChangeDefinition definition) : ITitleChangeDefinitionSource
    {
        public ValueTask<TitleChangeDefinition?> FindAsync(int sourceItemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<TitleChangeDefinition?>(sourceItemId == definition.SourceItemId ? definition : null);
    }

    private sealed class MissingPlacement(IItemPlacementDefinitionSource inner) : IItemPlacementDefinitionSource
    {
        public ValueTask<ItemPlacement?> GetAsync(int itemId, CancellationToken cancellationToken) =>
            itemId == 999_999_999
                ? ValueTask.FromResult<ItemPlacement?>(null)
                : inner.GetAsync(itemId, cancellationToken);
    }
}
