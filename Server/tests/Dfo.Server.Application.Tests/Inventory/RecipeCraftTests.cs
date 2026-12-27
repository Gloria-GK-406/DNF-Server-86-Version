using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.CompoundItem;
using Microsoft.Extensions.DependencyInjection;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class RecipeCraftTests
{
    [Theory]
    [InlineData(50001, OpeningRejection.MissingMaterial)]
    [InlineData(int.MaxValue, OpeningRejection.InvalidRequest)]
    [InlineData(-1, OpeningRejection.UnsupportedContent)]
    public async Task Unaffordable_or_invalid_batch_fee_leaves_all_assets_intact(int fee, OpeningRejection expected)
    {
        var recipes = new Recipes();
        recipes.Plan = recipes.Plan! with { GoldCost = fee };
        using var f = Fixture(recipes);
        await Seed(f, 2);
        Assert.Equal(expected, (await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f, 2))).Reason);
        Assert.Equal(100000, f.Gold);
        Assert.Equal(2, f.Count(1287));
        Assert.Equal(50, f.Count(3244));
        Assert.Equal(200, f.SharedCount(3262, 1));
        Assert.Equal(0, f.Count(1286));
    }

    [SkippableTheory]
    [InlineData(10002152, 500000, 2747859)]
    [InlineData(10002153, 1000000, 2747854)]
    [InlineData(10002154, 500000, 2747855)]
    [InlineData(10002155, 3000000, 2747856)]
    [InlineData(10002156, 3000000, 2747857)]
    public async Task Gold_only_drawing_charges_exact_balance_and_grants_one_piece(int drawing, int gold, int product)
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var f = new ShopFixture(s => s.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>(),
            useArchive: true);
        f.SetLevel(86);
        f.Sql($"UPDATE character_stats SET carried_gold={gold} WHERE character_id=1");
        await f.Seed(101, drawing, 1);
        var receipt = await Craft(f);
        Assert.Equal(0, f.Gold);
        Assert.Equal(0, receipt.GoldAfter);
        Assert.Equal(drawing, Assert.Single(receipt.Consumed).ItemId);
        Assert.Equal(0, f.Count(drawing));
        Assert.Equal(product, Assert.Single(receipt.Inventory.Rewards).ItemId);
    }

    [SkippableTheory]
    [InlineData(5103, 3239, 3, 500, 3246)]
    [InlineData(5104, 3246, 3, 1000, 3247)]
    [InlineData(5105, 3247, 3, 2000, 3248)]
    [InlineData(5107, 3241, 3, 500, 3292)]
    [InlineData(5108, 3292, 10, 500, 3291)]
    [InlineData(5109, 3248, 1, 200, 3287)]
    [InlineData(5110, 3287, 3, 500, 3288)]
    [InlineData(5111, 3288, 3, 1000, 3289)]
    [InlineData(5112, 3289, 3, 2000, 3290)]
    public async Task Mixed_gold_recipe_projects_balance_once_and_replay_cannot_charge_again(
        int drawing, int material, int count, int fee, int product)
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var f = new ShopFixture(s => s.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>(),
            useArchive: true);
        f.SetLevel(86);
        await f.Seed(101, drawing, 4);
        await f.Seed(140, material, count * 4, 3);
        foreach (var fresh in new[] { true, false })
            await EffectRequestTransport.Send(f, new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 7)
                { InboundOrdinal = fresh ? 1 : 2, SequenceIsFresh = fresh }, 101, 0, 2));
        var receipt = Assert.Single(f.Sender.Messages.OfType<CompoundItemResponse>()).Receipt;
        Assert.NotNull(receipt);
        Assert.Equal(2, receipt.Consumed.Length);
        Assert.DoesNotContain(receipt.Consumed, x => x.ItemId == 0);
        var remaining = 100000 - fee * 2;
        Assert.Equal(remaining, f.Gold);
        Assert.Equal(2, f.Count(drawing));
        Assert.Equal(count * 2, f.Count(material));
        Assert.Equal(2, f.Count(product));
        Assert.Contains(f.Sender.Batches.SelectMany(b => b.Frames), frame =>
            frame[0] == 0 && BitConverter.ToUInt16(frame, 1) == 0x0E && frame[15] == 0
            && BitConverter.ToUInt16(frame, 18) == 0 && BitConverter.ToInt32(frame, 24) == remaining);
    }

    [Fact]
    public async Task Equipment_drawing_can_consume_a_quest_stack()
    {
        using var f = Fixture(new Recipes { Plan = new([new(3244, 25)], [new(1286, 1)]) { SingleAttempt = true } });
        await f.Seed(101, 1287, 1);
        await f.Seed(177, 3244, 25, 4);
        await Craft(f);
        Assert.Equal(0, f.Count(3244));
        Assert.Equal(1, f.Count(1286));
    }

    [SkippableFact]
    public async Task Encoded_drawing_debits_the_selected_stack_and_grants_the_declared_multiple()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var f = new ShopFixture(s => s.AddSingleton<IItemPlacementDefinitionSource>(sp =>
            new PvfItemPlacementDefinitionSource(sp.GetRequiredService<PvfArchiveProvider>())), useArchive: true);
        await f.Seed(101, 2749497, 1);
        await f.Seed(140, 2749496, 4, 3);
        await Craft(f);
        Assert.Equal(0, f.Count(2749497));
        Assert.Equal(0, f.Count(2749496));
        Assert.Equal(3, f.Count(2749502));
    }

    [SkippableFact]
    public async Task Type_zero_deterministic_titles_keep_their_batch_contract()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var f = new ShopFixture(s => s.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>(),
            useArchive: true);
        f.SetLevel(86);
        var recipes = f.Services.GetRequiredService<IRecipeContentSource>();
        var placements = f.Services.GetRequiredService<IItemPlacementDefinitionSource>();
        for (var id = 1242; id <= 1246; id++)
            Assert.False(Assert.IsType<RecipePlan>(await recipes.GetAsync(id, default)).SingleAttempt);
        await f.Seed(101, 1242, 2);
        var index = 0;
        foreach (var (id, count) in new[] { (2610027, 30), (2610025, 30), (2610024, 60) })
        {
            var placement = Assert.IsType<ItemPlacement>(await placements.GetAsync(id, default));
            await f.Seed(A21InventoryLayout.ToGameSlot(new(placement.Destination.Space, index++)).Index, id, count, placement.ItemKind);
        }
        await Craft(f, 2);
        Assert.Equal(0, f.Count(1242));
        Assert.Equal(2, f.Count(26343));
    }

    [Fact]
    public async Task Profession_and_single_attempt_checks_precede_material_consumption()
    {
        using var f = Fixture(new Recipes { Plan = new([new(3244, 25)], [new(1286, 1)])
            { DisjointerLevel = 9, SingleAttempt = true } });
        await Seed(f, 2);
        Assert.Equal(OpeningRejection.InvalidRequest, (await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f, 2))).Reason);
        Assert.Equal(OpeningRejection.ItemUnusable, (await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f))).Reason);
        Assert.Equal(2, f.Count(1287));
        Assert.Equal(50, f.Count(3244));
        Assert.Equal(0, f.Count(1286));
    }

    [Fact]
    public async Task Shared_material_output_stays_unsupported_and_cannot_consume_recipe_costs()
    {
        var content = new OpeningContent();
        content.Items[3037] = new(3037, new(11, 1000, new(BusinessInventorySpace.Material, 0, 55)), 0, false, [], null, true);
        using var f = new ShopFixture(s =>
        {
            s.AddSingleton<IRecipeContentSource>(new Recipes { Plan = new([new(3244, 25), new(3262, 100)], [new(3037, 2)]) });
            s.AddSingleton<IPackageOpeningDefinitionSource>(content);
            s.AddSingleton<IItemUseRuleDefinitionSource>(content);
            s.AddSingleton<IItemPlacementDefinitionSource>(content);
        });
        await Seed(f);
        var refusal = await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f));
        Assert.Equal(OpeningRejection.UnsupportedContent, refusal.Reason);
        Assert.Equal(1, f.Count(1287)); Assert.Equal(25, f.Count(3244));
        Assert.Equal(100, f.SharedCount(3262)); Assert.Equal(0, f.SharedCount(3037));
    }

    [Fact]
    public async Task Event_projection_filters_only_exhausted_crystals_and_keeps_positive_balances()
    {
        using var f = Fixture(new Recipes { Plan = new([new(3262, 100), new(3037, 10)], [new(1286, 1)]) });
        await Seed(f); await f.SeedShared(3037, 20, 1);
        await EffectRequestTransport.Send(f,
            new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 7)
                { InboundOrdinal = 1, SequenceIsFresh = true }, 101, 0, 1));
        var receipt = Assert.Single(f.Sender.Messages.OfType<CompoundItemResponse>()).Receipt!;
        Assert.Equal(2, receipt.Consumed.Count(x => x.Slot.Space == BusinessInventorySpace.SharedMaterial)); // Publishers keep complete event facts, including zero.
        var entries = f.Sender.Messages.SelectMany(message => ResourceEntries(f, message)).ToArray();
        Assert.DoesNotContain(entries, entry => BitConverter.ToInt32(entry, 2) == 3262);
        var clear = Assert.Single(entries, entry => BitConverter.ToInt32(entry, 2) == 3037);
        Assert.Equal(10, BitConverter.ToInt32(clear, 6));
    }

    [Fact]
    public async Task Last_crystal_is_consumed_by_ack_without_a_zero_quantity_notification_and_next_craft_fails()
    {
        using var f = Fixture(); await Seed(f, 2);
        await f.SeedShared(3262, 100, 1);
        await EffectRequestTransport.Send(f, new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 7)
            { InboundOrdinal = 1, SequenceIsFresh = true }, 101, 0, 1));
        var receipt = Assert.Single(f.Sender.Messages.OfType<CompoundItemResponse>()).Receipt!;
        Assert.Contains(new BusinessSlot(BusinessInventorySpace.SharedMaterial, 5), receipt.Inventory.Cleared);
        Assert.DoesNotContain(f.Sender.Messages, message => ResourceEntries(f, message)
            .Any(entry => BitConverter.ToInt32(entry, 2) == 3262 && BitConverter.ToInt32(entry, 6) == 0));
        await EffectRequestTransport.Send(f, new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 8)
            { InboundOrdinal = 2, SequenceIsFresh = true }, 101, 0, 1));
        Assert.Null(f.Sender.Messages.OfType<CompoundItemResponse>().Last().Receipt);
        Assert.Equal(1, f.Count(1286)); Assert.Equal(1, f.Count(1287)); Assert.Equal(25, f.Count(3244));
        Assert.Equal(0, f.SharedCount(3262, 1));
    }

    private static IEnumerable<byte[]> ResourceEntries(ShopFixture f, IServerNetworkMessage message)
    {
        var registration = f.Services.GetServices<Dfo.Server.Abstractions.Networking.ServerMessageEncoderRegistration>()
            .Single(x => x.MessageType == message.GetType());
        var encoder = (Dfo.Server.Abstractions.Networking.IServerMessageEncoder)f.Services.GetRequiredService(registration.EncoderType);
        foreach (var frame in encoder.Encode(message))
        {
            if (frame[0] != 0 || BitConverter.ToUInt16(frame, 1) != 0x0E) continue;
            for (var index = 0; index < BitConverter.ToUInt16(frame, 16); index++)
                yield return frame.AsSpan(18 + index * 101, 101).ToArray();
        }
    }

    private sealed class Recipes : IRecipeContentSource
    {
        public RecipePlan? Plan { get; set; } = new([new(3244, 25), new(3262, 100)], [new(1286, 1)]);
        public ValueTask<RecipePlan?> GetAsync(int id, CancellationToken ct) => ValueTask.FromResult(id == 1287 ? Plan : null);
    }
    private static ShopFixture Fixture(Recipes? recipes = null, int limit = 1000, Action<IServiceCollection>? configure = null)
    {
        var content = new OpeningContent();
        content.Items[1286] = new(1286, new(2, limit, new(BusinessInventorySpace.Consumable, 0, 1)), 0, false, [], null, true);
        return new ShopFixture(services =>
        {
            services.AddSingleton<IRecipeContentSource>(recipes ?? new Recipes());
            services.AddSingleton<IPackageOpeningDefinitionSource>(content);
            services.AddSingleton<IItemPlacementDefinitionSource>(content);
            services.AddSingleton<IItemUseRuleDefinitionSource>(content);
            configure?.Invoke(services);
        });
    }
    internal static ShopFixture ProtocolFixture(Action<IServiceCollection> configure) => Fixture(configure: configure);
    private static Task<RecipeCraftReceipt> Craft(ShopFixture f, int count = 1) =>
        OpeningDomainTestDriver.Recipe(f, f.Session, new(BusinessInventorySpace.Consumable, 36), count);
    internal static async Task Seed(ShopFixture f, int count = 1)
    {
        await f.Seed(101, 1287, count); await f.Seed(140, 3244, 25 * count, 3);
        await f.SeedShared(3262, 100 * count, 1);
    }
    [SkippableFact]
    public async Task Real_pvf_crafting_enforces_level_and_persists_book_with_real_placement()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var f = new ShopFixture(s => s.AddSingleton<IItemPlacementDefinitionSource>(sp =>
            new PvfItemPlacementDefinitionSource(sp.GetRequiredService<PvfArchiveProvider>())), useArchive: true);
        await Seed(f);
        Assert.Equal(OpeningRejection.ItemUnusable, (await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f))).Reason);
        Assert.Equal(1, f.Count(1287)); Assert.Equal(100, f.SharedCount(3262, 1));
        f.Sql($"UPDATE characters SET level=85,exp={f.ExperienceForLevel(85)} WHERE character_id=1");
        var result = await Craft(f);
        Assert.Equal(1, f.Count(1286)); Assert.Equal(0, f.Count(1287)); Assert.Equal(0, f.Count(3244));
        Assert.Equal(1286, Assert.Single(result.Inventory.Rewards).ItemId);
    }
    [Fact]
    public async Task Success_persists_all_costs_and_book_without_charging_gold()
    {
        using var f = Fixture(); await Seed(f);
        var receipt = await Craft(f);
        Assert.Equal(0, f.Count(1287)); Assert.Equal(0, f.Count(3244)); Assert.Equal(1, f.Count(1286));
        Assert.Equal(0, f.SharedCount(3262, 1)); Assert.Equal(100000, f.Gold);
        Assert.Equal(3, receipt.Consumed.Length); Assert.Equal(1, Assert.Single(receipt.Inventory.Rewards).Count);
        TestGameplay.Run(f.Services, () => f.Services.GetRequiredService<ICharacterContainerDomainService>().Clear(f.Session.CharacterId));
        f.Select(1);
        var bag = f.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>().GetStore(f.Session.CharacterId, BusinessInventoryStoreKind.Item)
            .GetContainer(Assert.Single(receipt.Inventory.Rewards).Slot!.Value.Space);
        Assert.Equal(1, (await bag.GetAllAsync(default)).Where(x => x.ItemId == 1286).Sum(x => x.Count));
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Missing_material_never_debits_any_asset(bool account)
    {
        using var f = Fixture(); await f.Seed(101, 1287, 1); await f.Seed(140, 3244, account ? 25 : 24, 3);
        await f.SeedShared(3262, (account ? 99 : 100), 1);
        var rejected = await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f));
        Assert.Equal(OpeningRejection.MissingMaterial, rejected.Reason); Assert.Equal(1, f.Count(1287));
        Assert.Equal(account ? 25 : 24, f.Count(3244)); Assert.Equal(account ? 99 : 100, f.SharedCount(3262, 1));
        Assert.Equal(0, f.Count(1286));
    }
    [Fact]
    public async Task Materials_across_piles_are_combined_and_batch_scales_costs()
    {
        using var f = Fixture(); await Seed(f, 2); await f.Seed(140, 3244, 20, 3); await f.Seed(141, 3244, 30, 3);
        await Craft(f, 2); Assert.Equal(2, f.Count(1286)); Assert.Equal(0, f.Count(3244)); Assert.Equal(0, f.Count(1287));
    }
    [Fact]
    public async Task No_room_rolls_back_account_debit_as_well_as_physical_costs()
    {
        var recipes = new Recipes();
        recipes.Plan = recipes.Plan! with { GoldCost = 231 };
        using var f = Fixture(recipes); await Seed(f, 2);
        await f.Seed(65, 6000, 1); await f.Seed(66, 6000, 1);
        for (var slot = 3; slot <= 8; slot++) await f.Seed(slot, 6000, 1);
        var rejected = await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f));
        Assert.Equal(100000, f.Gold);
        Assert.Equal(OpeningRejection.NoRoom, rejected.Reason); Assert.Equal(200, f.SharedCount(3262, 1));
        Assert.Equal(2, f.Count(1287)); Assert.Equal(50, f.Count(3244)); Assert.Equal(0, f.Count(1286));
    }
    [Fact]
    public async Task The_slot_freed_by_the_drawing_can_receive_the_book()
    {
        var content = new OpeningContent(); content.Items[1286] = new(1286, new(2, 1000,
            new(BusinessInventorySpace.Consumable, 36, 36)), 0, false, [], null, true);
        using var f = new ShopFixture(s => { s.AddSingleton<IRecipeContentSource>(new Recipes());
            s.AddSingleton<IPackageOpeningDefinitionSource>(content); s.AddSingleton<IItemUseRuleDefinitionSource>(content);
            s.AddSingleton<IItemPlacementDefinitionSource>(content); });
        f.Sql("INSERT INTO character_container_state(character_id,list_type,list_param16) VALUES(1,0,8)");
        await Seed(f); for (var i = 3; i <= 8; i++) await f.Seed(i, 6000, 1);
        var receipt = await Craft(f); Assert.Equal(new(BusinessInventorySpace.Consumable, 36), Assert.Single(receipt.Inventory.Rewards).Slot);
    }
    [Fact]
    public async Task Expired_inputs_and_insufficient_drawing_count_fail_before_debit()
    {
        using var f = Fixture(); await Seed(f); await f.SeedCore(140, StackableItemCore.Create(3, 3244, 25)
            with { ExpireTime = checked((int)f.Clock.GetUtcNow().AddSeconds(-1).ToUnixTimeSeconds()) });
        Assert.Equal(OpeningRejection.MissingMaterial, (await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f))).Reason);
        await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f, 2));
        Assert.Equal(100, f.SharedCount(3262, 1)); Assert.Equal(1, f.Count(1287));
    }
    [Fact]
    public async Task Storage_failure_rolls_back_and_sends_no_success_ack()
    {
        using var f = Fixture(); await Seed(f);
        f.Sql("CREATE TRIGGER reject_recipe BEFORE INSERT ON item_slots BEGIN SELECT RAISE(ABORT,'recipe-test'); END");
        await Assert.ThrowsAnyAsync<Exception>(() => Craft(f));
        Assert.Equal(1, f.Count(1287)); Assert.Equal(25, f.Count(3244));
        Assert.Equal(100, f.SharedCount(3262, 1)); Assert.Empty(f.Sender.Messages);
    }
    [Fact]
    public async Task Replay_refreshes_absolute_state_without_another_delta_ack_or_craft()
    {
        using var f = Fixture(); await Seed(f, 2);
        f.Sender.BeforeSend = () => { Assert.Equal(1, f.Count(1286)); Assert.Equal(100, f.SharedCount(3262, 1)); };
        await EffectRequestTransport.Send(f, new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 7)
            { InboundOrdinal = 1, SequenceIsFresh = true }, 101, 0, 1));
        await EffectRequestTransport.Send(f, new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 7)
            { InboundOrdinal = 2, SequenceIsFresh = false }, 101, 0, 1));
        Assert.Single(f.Sender.Messages.OfType<CompoundItemResponse>()); Assert.Equal(1, f.Count(1286)); Assert.Equal(1, f.Count(1287));
    }
    [Fact]
    public async Task A_late_replay_refreshes_current_balances_instead_of_the_original_receipt()
    {
        using var f = Fixture(); await Seed(f, 2);
        await EffectRequestTransport.Send(f, new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 7)
            { InboundOrdinal = 1, SequenceIsFresh = true }, 101, 0, 1));
        await EffectRequestTransport.Send(f, new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 8)
            { InboundOrdinal = 2, SequenceIsFresh = true }, 101, 0, 1));
        var prior = Assert.IsType<CompoundItemResponse>(f.Sender.Messages[0]).Receipt!;
        var refreshed = await f.Services.GetRequiredService<IRecipeCraftDomainService>().RefreshAsync(prior, default);
        Assert.Contains(new BusinessSlot(BusinessInventorySpace.SharedMaterial, 5), refreshed.Inventory.Cleared);
        Assert.Equal(2, Assert.Single(refreshed.Inventory.Updates.Where(x => x.Core.ItemId == 1286)).Core.ToCore().Value);
        await EffectRequestTransport.Send(f, new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 7)
            { InboundOrdinal = 3, SequenceIsFresh = false }, 101, 0, 1));
        Assert.Equal(2, f.Sender.Messages.OfType<CompoundItemResponse>().Count()); Assert.Equal(2, f.Count(1286));
    }
    [Fact]
    public async Task Item_id_mode_and_invalid_tail_cannot_bypass_inventory_drawing()
    {
        using var f = Fixture(); await Seed(f);
        await EffectRequestTransport.Send(f,
            new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 7) { InboundOrdinal = 1, SequenceIsFresh = true }, 1287, 1, 1));
        Assert.Null(Assert.Single(f.Sender.Messages.OfType<CompoundItemResponse>()).Receipt);
        Assert.Equal(1, f.Count(1287)); Assert.Equal(0, f.Count(1286));
    }
}
