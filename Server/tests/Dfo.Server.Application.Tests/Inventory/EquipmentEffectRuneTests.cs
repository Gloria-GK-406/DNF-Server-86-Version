using System.Buffers.Binary;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.EquipmentEffectRune;
using Dfo.Server.Protocol.Game.UseStackable;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class EquipmentEffectRuneTests
{
    private const int PeachRuneId = 2682369;
    private const int RemoveRuneId = 2682371;
    private const int RareWeaponId = 101010339;
    private const int CommonWeaponId = 27600;
    private const int ArmorId = 10400;
    private const int GoldenCandleId = 14;

    [Fact]
    public async Task Rule_service_validates_rarity_attach_type_seal_lock_and_effect_transitions()
    {
        var now = new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
        var rules = new EquipmentEffectRuneRuleService(
            new FakeRuneSource(new Dictionary<int, EquipmentEffectRuneDefinition>
            {
                [PeachRuneId] = new(PeachRuneId, 1),
                [2682370] = new(2682370, 2),
                [RemoveRuneId] = new(RemoveRuneId, 0),
            }),
            new FakeEquipmentSource(new Dictionary<int, EquipmentDefinition>
            {
                [100] = new(1, 1, 0, "weapon", 45) { AttachType = "free" },
                [101] = new(1, 1, 1, "weapon", 45) { AttachType = "trade" },
                [102] = new(75, 77, 2, "weapon", 45) { AttachType = "sealing" },
                [103] = new(75, 77, 4, "weapon", 45) { AttachType = "account" },
                [104] = new(75, 77, 3, "coat", 33) { AttachType = "trade" },
            }));

        var peach = Stack(PeachRuneId);
        var other = Stack(2682370);
        var remove = Stack(RemoveRuneId);

        Assert.Equal(EquipmentEffectRuneRejection.InvalidTarget,
            (await rules.EvaluateAsync(peach, Equip(100), now, default)).Rejection);
        Assert.Equal(EquipmentEffectRuneRejection.InvalidTarget,
            (await rules.EvaluateAsync(peach, Equip(101), now, default)).Rejection);
        Assert.Equal(EquipmentEffectRuneRejection.InvalidTarget,
            (await rules.EvaluateAsync(peach, Equip(103), now, default)).Rejection);
        Assert.Equal(EquipmentEffectRuneRejection.InvalidTarget,
            (await rules.EvaluateAsync(peach, Equip(104), now, default)).Rejection);
        Assert.Equal(EquipmentEffectRuneRejection.SealedTarget,
            (await rules.EvaluateAsync(peach, Equip(102) with { SealFlag = 1 }, now, default)).Rejection);
        Assert.Equal(EquipmentEffectRuneRejection.Locked,
            (await rules.EvaluateAsync(peach, Equip(102) with { EquipmentLockId = 1 }, now, default)).Rejection);
        Assert.Equal(EquipmentEffectRuneRejection.Locked,
            (await rules.EvaluateAsync(peach with { SortLockFlag = 1 }, Equip(102), now, default)).Rejection);
        Assert.Equal(EquipmentEffectRuneRejection.NotEquipment,
            (await rules.EvaluateAsync(peach, Stack(1085), now, default)).Rejection);
        Assert.Equal(EquipmentEffectRuneRejection.RuneUnavailable,
            (await rules.EvaluateAsync(Stack(1085), Equip(102), now, default)).Rejection);

        var applied = await rules.EvaluateAsync(peach, Equip(102), now, default);
        Assert.True(applied.Allowed);
        Assert.Equal((ushort)1, applied.NextEffectId);

        Assert.Equal(EquipmentEffectRuneRejection.SameEffect,
            (await rules.EvaluateAsync(peach, Equip(102) with { Rune = 1 }, now, default)).Rejection);

        var overwritten = await rules.EvaluateAsync(other, Equip(102) with { Rune = 1 }, now, default);
        Assert.True(overwritten.Allowed);
        Assert.Equal((ushort)2, overwritten.NextEffectId);

        Assert.Equal(EquipmentEffectRuneRejection.NoEffectToRemove,
            (await rules.EvaluateAsync(remove, Equip(102), now, default)).Rejection);

        var removed = await rules.EvaluateAsync(remove, Equip(102) with { Rune = 1 }, now, default);
        Assert.True(removed.Allowed);
        Assert.Equal((ushort)0, removed.NextEffectId);
    }

    [Fact]
    public void Payload_codec_matches_A21_17_byte_success_and_2_byte_error_layouts()
    {
        var success = AddEquipmentEffectPayloadCodec.Encode(
            new AddEquipmentEffectResponse(true, TargetItemId: RareWeaponId, EffectId: 1, TargetSlot: 12));
        Assert.Equal(17, success.Length);
        Assert.Equal(1, success[0]);
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(success.AsSpan(1, 4)));
        Assert.Equal(RareWeaponId, BinaryPrimitives.ReadInt32LittleEndian(success.AsSpan(5, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(success.AsSpan(9, 4)));
        Assert.Equal(12, BinaryPrimitives.ReadInt32LittleEndian(success.AsSpan(13, 4)));

        var error = AddEquipmentEffectPayloadCodec.Encode(new AddEquipmentEffectResponse(false, ErrorCode: 0x12));
        Assert.Equal(new byte[] { 0x00, 0x12 }, error);
    }

    [SkippableFact]
    public async Task Protocol_0x039F_applies_and_removes_weapon_effect_and_ignores_replays()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        using var shop = ArchiveFixture();
        await shop.SeedCore(12, StackableItemCore.Create(1, RareWeaponId, 1) with { Durability = 45, SealFlag = 0 });
        await shop.SeedCore(65, StackableItemCore.Create(2, PeachRuneId, 2));
        await shop.SeedCore(66, StackableItemCore.Create(2, RemoveRuneId, 1));

        await EffectRequestTransport.Send(shop, new AddEquipmentEffectRequest(
            new GameMessageMetadata(1, 0x039F, 0, 1), TargetSlot: 12, RuneSlot: 65));

        var ack = Assert.Single(shop.Sender.Messages.OfType<AddEquipmentEffectResponse>());
        Assert.True(ack.Success);
        Assert.Equal(RareWeaponId, ack.TargetItemId);
        Assert.Equal(1u, ack.EffectId);
        Assert.Equal(12, ack.TargetSlot);
        Assert.Equal(1, shop.Count(PeachRuneId));
        var updatedWeapon = await ReadSlotAsync(shop, new(BusinessInventorySpace.CarriedEquipment, 3));
        Assert.NotNull(updatedWeapon);
        Assert.Equal((ushort)1, updatedWeapon!.Rune);

        // Two NOTI-0x000E updates (rune + weapon) must precede the CMD 0x039F ACK.
        var ordered = shop.Sender.Messages.ToList();
        var ackIndex = ordered.IndexOf(ack);
        var notiIndices = ordered
            .Select((message, index) => (message, index))
            .Where(pair => pair.message is InventoryDeltaMessage)
            .Select(pair => pair.index)
            .ToArray();
        Assert.Equal(2, notiIndices.Length);
        Assert.All(notiIndices, index => Assert.True(index < ackIndex));

        // Same sequence replay must not deduct a second rune.
        shop.Sender.Messages.Clear();
        await EffectRequestTransport.Send(shop, new AddEquipmentEffectRequest(
            new GameMessageMetadata(1, 0x039F, 0, 1), TargetSlot: 12, RuneSlot: 65));
        Assert.Equal(1, shop.Count(PeachRuneId));

        // Removal rune clears Rune to 0 and consumes the single stack.
        shop.Sender.Messages.Clear();
        await EffectRequestTransport.Send(shop, new AddEquipmentEffectRequest(
            new GameMessageMetadata(1, 0x039F, 0, 2), TargetSlot: 12, RuneSlot: 66));
        var removeAck = Assert.Single(shop.Sender.Messages.OfType<AddEquipmentEffectResponse>());
        Assert.True(removeAck.Success);
        Assert.Equal(0u, removeAck.EffectId);
        Assert.Equal(0, shop.Count(RemoveRuneId));
        var clearedWeapon = await ReadSlotAsync(shop, new(BusinessInventorySpace.CarriedEquipment, 3));
        Assert.Equal((ushort)0, clearedWeapon!.Rune);
    }

    [SkippableFact]
    public async Task Invalid_targets_malformed_body_and_0x002C_never_consume_the_rune()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        using var shop = ArchiveFixture();
        await shop.SeedCore(12, StackableItemCore.Create(1, CommonWeaponId, 1) with { Durability = 45, SealFlag = 0 });
        await shop.SeedCore(13, StackableItemCore.Create(1, RareWeaponId, 1) with { Durability = 45, SealFlag = 1 });
        await shop.SeedCore(14, StackableItemCore.Create(1, ArmorId, 1) with { Durability = 33, SealFlag = 0 });
        await shop.SeedCore(65, StackableItemCore.Create(2, PeachRuneId, 3));

        // Common weapon -> 0x11
        await EffectRequestTransport.Send(shop, new AddEquipmentEffectRequest(
            new GameMessageMetadata(1, 0x039F, 0, 1), TargetSlot: 12, RuneSlot: 65));
        var common = Assert.Single(shop.Sender.Messages.OfType<AddEquipmentEffectResponse>());
        Assert.False(common.Success);
        Assert.Equal(0x11, common.ErrorCode);

        // Sealed weapon -> 0x12
        shop.Sender.Messages.Clear();
        await EffectRequestTransport.Send(shop, new AddEquipmentEffectRequest(
            new GameMessageMetadata(1, 0x039F, 0, 2), TargetSlot: 13, RuneSlot: 65));
        var sealedResp = Assert.Single(shop.Sender.Messages.OfType<AddEquipmentEffectResponse>());
        Assert.False(sealedResp.Success);
        Assert.Equal(0x12, sealedResp.ErrorCode);

        // Armor -> 0x11
        shop.Sender.Messages.Clear();
        await EffectRequestTransport.Send(shop, new AddEquipmentEffectRequest(
            new GameMessageMetadata(1, 0x039F, 0, 3), TargetSlot: 14, RuneSlot: 65));
        var armor = Assert.Single(shop.Sender.Messages.OfType<AddEquipmentEffectResponse>());
        Assert.False(armor.Success);
        Assert.Equal(0x11, armor.ErrorCode);

        // Empty target slot -> 0x04
        shop.Sender.Messages.Clear();
        await EffectRequestTransport.Send(shop, new AddEquipmentEffectRequest(
            new GameMessageMetadata(1, 0x039F, 0, 4), TargetSlot: 15, RuneSlot: 65));
        var missing = Assert.Single(shop.Sender.Messages.OfType<AddEquipmentEffectResponse>());
        Assert.False(missing.Success);
        Assert.Equal(0x04, missing.ErrorCode);

        // Malformed body -> 0x11
        shop.Sender.Messages.Clear();
        await EffectRequestTransport.Send(shop, new AddEquipmentEffectRequest(
            new GameMessageMetadata(1, 0x039F, 0, 5), TargetSlot: -1, RuneSlot: -1, Valid: false));
        var invalid = Assert.Single(shop.Sender.Messages.OfType<AddEquipmentEffectResponse>());
        Assert.False(invalid.Success);
        Assert.Equal(0x11, invalid.ErrorCode);

        // Ordinary 0x002C use must also refuse [equipment effect] without deducting.
        shop.Sender.Messages.Clear();
        var useBody = new byte[11];
        BinaryPrimitives.WriteInt16LittleEndian(useBody.AsSpan(0, 2), 65);
        useBody[2] = (byte)InventoryContainerType.Main;
        BinaryPrimitives.WriteInt32LittleEndian(useBody.AsSpan(3, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(useBody.AsSpan(7, 4), PeachRuneId);
        await EffectRequestTransport.SendRaw(shop, new GameMessageMetadata(1, 0x002C, 0, 6), useBody);
        var useAck = Assert.Single(shop.Sender.Messages.OfType<UseStackableResponse>());
        Assert.NotNull(useAck.ErrorCode);

        Assert.Equal(3, shop.Count(PeachRuneId));
    }

    [SkippableFact]
    public async Task Golden_candle_reseal_and_template_upgrade_clear_rune_while_reinforcement_keeps_it()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        using var shop = ArchiveFixture();
        await shop.SeedCore(12, StackableItemCore.Create(1, RareWeaponId, 1) with { Durability = 45, SealFlag = 0, Rune = 1 });
        await shop.SeedCore(13, StackableItemCore.Create(1, RareWeaponId, 1) with { Durability = 45, SealFlag = 0, Rune = 1 });
        await shop.SeedCore(65, StackableItemCore.Create(2, GoldenCandleId, 100));

        var firstSlot = new BusinessSlot(BusinessInventorySpace.CarriedEquipment, 3);
        var secondSlot = new BusinessSlot(BusinessInventorySpace.CarriedEquipment, 4);

        // Reinforcement preserves Rune; Reseal clears Rune.
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using var tx = scope.Begin();
            var eq = shop.Services.GetRequiredService<IEquipmentDomainService>().Of(shop.Session.CharacterId);
            var first = await eq.FindAtAsync(firstSlot, default);
            Assert.NotNull(first);
            var reinforced = await first!.SetReinforcementLevelAsync(7, default);
            Assert.Equal((ushort)1, reinforced.Snapshot.Rune);

            var reseal = await shop.Services.GetRequiredService<IEquipmentResealDomainService>().TryResealAsync(
                shop.Session, firstSlot, RareWeaponId, new(BusinessInventorySpace.Consumable, 0), default);
            Assert.NotNull(reseal);
            Assert.Equal(EquipmentQualityRejection.None, reseal!.Rejection);
            Assert.Equal((byte)1, reseal.Receipt!.Equipment.SealFlag);
            Assert.Equal((ushort)0, reseal.Receipt.Equipment.Rune);

            // TransformAsync (recipe upgrade / emancipation / growth) clears Rune.
            var second = await eq.FindAtAsync(secondSlot, default);
            Assert.NotNull(second);
            var transformed = await second!.TransformAsync(CommonWeaponId, item => item, default);
            Assert.Equal((ushort)0, transformed.Snapshot.Rune);
            await tx.CommitAsync(default);
            return true;
        });

        Assert.Equal((ushort)0, (await ReadSlotAsync(shop, firstSlot))!.Rune);
        Assert.Equal((ushort)0, (await ReadSlotAsync(shop, secondSlot))!.Rune);
    }

    private static ShopFixture ArchiveFixture() => new(services =>
    {
        services.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>();
        services.AddSingleton<IEquipmentDefinitionSource, PvfEquipmentDefinitionSource>();
        services.AddSingleton<IEquipmentResealContentSource, PvfEquipmentResealContentSource>();
    }, useArchive: true);

    private static async Task<ItemSnapshot?> ReadSlotAsync(ShopFixture shop, BusinessSlot slot) =>
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using var tx = scope.Begin();
            var bound = shop.Services.GetRequiredService<IBusinessInventorySlotDomainService>()
                .Find(shop.Session.CharacterId, slot);
            return bound is null ? null : (await bound.Container.GetAsync(bound.Slot.Index, default))?.Snapshot;
        });

    private static ItemSnapshot Stack(int itemId, int count = 1) => new()
    {
        ItemId = itemId,
        Count = count,
        IsPile = true,
        LegacyKind = 2,
        Type = ItemTraits.Consumable,
    };

    private static ItemSnapshot Equip(int itemId) => new()
    {
        ItemId = itemId,
        Count = 1,
        IsPile = false,
        LegacyKind = 1,
        Type = ItemTraits.Equipment,
    };

    private sealed class FakeRuneSource(IReadOnlyDictionary<int, EquipmentEffectRuneDefinition> defs)
        : IEquipmentEffectRuneDefinitionSource
    {
        public ValueTask<EquipmentEffectRuneDefinition?> FindAsync(int runeItemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(defs.TryGetValue(runeItemId, out var def) ? def : null);
    }

    private sealed class FakeEquipmentSource(IReadOnlyDictionary<int, EquipmentDefinition> defs)
        : IEquipmentDefinitionSource
    {
        public ValueTask<int> InitializeAsync(CancellationToken cancellationToken) => ValueTask.FromResult(defs.Count);
        public ValueTask<EquipmentDefinition?> GetEquipmentAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(defs.TryGetValue(itemId, out var def) ? def : null);
    }
}
