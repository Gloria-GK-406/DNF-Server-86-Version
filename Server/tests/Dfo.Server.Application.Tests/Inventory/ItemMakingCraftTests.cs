using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Protocol.Game.CompoundItem;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class ItemMakingCraftTests
{
    [SkippableFact]
    public async Task A_rare_weapon_crosses_a_threshold_once_and_updates_only_the_selected_character()
    {
        using var f = Create();
        const int drawing = 10087140;
        var plan = await Supply(f, drawing);
        var store = f.Services.GetRequiredService<IItemMakingProgressStore>();
        f.InTransaction(() => { store.WriteAsync(f.Session.CharacterId, 0, 19, default).GetAwaiter().GetResult(); return true; });
        await Send(f, true);
        var receipt = Assert.Single(f.Sender.Messages.OfType<CompoundItemResponse>()).Receipt;
        Assert.NotNull(receipt);
        var gain = Assert.Single(f.Sender.Messages.OfType<ItemMakingPointMessage>()).Change;
        Assert.Equal(receipt.ItemMaking, gain);
        Assert.Empty(f.Sender.Messages.OfType<GameServerNoticeMessage>());
        Assert.Equal(0, gain.Category);
        Assert.InRange((int)gain.Gain, 2, 3);
        Assert.Equal(19 + gain.Gain, Read(f, 0));
        Assert.Equal(0, Read(f, 1));
        var reward = Assert.Single(receipt.Inventory.Rewards);
        Assert.Equal(Assert.Single(plan.Produced).ItemId, reward.ItemId);
        var created = Assert.Single(receipt.Inventory.Updates.Where(x => x.Slot == reward.Slot)).Core;
        Assert.InRange((int)created.ReinforcementLevel, 4, 12);
        Assert.Equal(0, f.Count(drawing));
        Assert.Equal(1, f.Count(reward.ItemId));
        foreach (var cost in plan.Required)
            Assert.Equal(0, AccountMaterialCatalog.ContainsItem(cost.ItemId) ? f.SharedCount(cost.ItemId) : f.Count(cost.ItemId));
        await Send(f, false);
        var restored = Assert.Single(Assert.Single(f.Sender.Messages.OfType<SkillPointSlotStateMessage>()).Slots);
        Assert.Equal(0, restored.SlotIndex);
        Assert.Equal(19 + gain.Gain, restored.Value);
        Assert.Single(f.Sender.Messages.OfType<ItemMakingPointMessage>());
        Assert.Equal(19 + gain.Gain, Read(f, 0));
        f.Select(2);
        Assert.Equal(0, Read(f, 0));
    }

    [SkippableFact]
    public async Task Insufficient_skill_reports_the_gate_without_charging_any_material()
    {
        using var f = Create();
        var plan = await Supply(f, 2631000);
        await Send(f, true);
        Assert.Null(Assert.Single(f.Sender.Messages.OfType<CompoundItemResponse>()).Receipt);
        var notice = Assert.Single(f.Sender.Messages.OfType<GameServerNoticeMessage>());
        Assert.Equal(0, notice.Mode);
        Assert.Equal("无法制作。武器制作最低需要4级，当前1级。", notice.Text);
        Assert.Equal(0, Read(f, 0));
        Assert.Equal(1, f.Count(2631000));
        Assert.Equal(0, f.Count(510013));
        foreach (var cost in plan.Required)
            Assert.Equal(cost.Count, AccountMaterialCatalog.ContainsItem(cost.ItemId) ? f.SharedCount(cost.ItemId) : f.Count(cost.ItemId));
    }

    [SkippableFact]
    public async Task Master_gets_one_net_discount_and_a_quality_floor_even_on_replay()
    {
        using var f = Create();
        await Supply(f, 10087140);
        SetPoints(f, 0, 140);
        await Send(f, true);
        var receipt = Assert.IsType<RecipeCraftReceipt>(Assert.Single(f.Sender.Messages.OfType<CompoundItemResponse>()).Receipt);
        Assert.Equal(22, receipt.MaterialsSaved);
        Assert.Equal(80, Assert.Single(receipt.Consumed.Where(c => c.ItemId == 3037)).Count);
        Assert.Equal(10, Assert.Single(receipt.Consumed.Where(c => c.ItemId == 3153)).Count);
        var product = Assert.Single(receipt.Inventory.Rewards);
        var piece = Assert.Single(receipt.Inventory.Updates.Where(x => x.Slot == product.Slot)).Core;
        Assert.Equal(piece.InstanceValue, EquipmentQualitySeeds.WithFloor(piece.InstanceValue, 80));
        Assert.InRange((int)piece.ReinforcementLevel, 8, 12);
        await Send(f, false);
        var notice = Assert.Single(f.Sender.Messages.OfType<GameServerNoticeMessage>());
        Assert.Equal(GameServerNoticeModes.ChatLine, notice.Mode);
        Assert.Contains("22", notice.Text);
        Assert.Equal(20, f.SharedCount(3037));
        Assert.Equal(2, f.Count(3153));
        Assert.Equal(0, f.Count(3050));
        Assert.Equal(0, f.Count(3162));
        Assert.Equal(0, f.Count(10087140));
        Assert.Equal(1, f.Count(product.ItemId));
        Assert.Equal(140, Read(f, 0));
    }

    [SkippableFact]
    public async Task Savings_cannot_substitute_for_missing_upfront_materials()
    {
        using var f = Create();
        await Supply(f, 10087140, 99);
        SetPoints(f, 0, 140);
        Assert.Equal(OpeningRejection.MissingMaterial, (await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f))).Reason);
        Assert.Equal(99, f.SharedCount(3037));
        Assert.Equal(1, f.Count(10087140));
        Assert.Equal(12, f.Count(3153));
    }

    [SkippableFact]
    public async Task One_level_ahead_is_allowed_and_rarity_five_does_not_roll_reinforcement()
    {
        using var f = Create();
        await Supply(f, 2631000);
        SetPoints(f, 0, 60);
        var receipt = await Craft(f);
        Assert.Equal(510013, Assert.Single(receipt.Inventory.Rewards).ItemId);
        Assert.Equal(0, Assert.Single(receipt.Inventory.Updates.Where(x => x.Core.ItemId == 510013)).Core.ReinforcementLevel);
        Assert.InRange(Read(f, 0), 63, 65);
        var item = Assert.Single(receipt.Inventory.Updates.Where(x => x.Core.ItemId == 510013)).Core;
        var template = f.Services.GetRequiredService<IEquipmentDefinitionSource>();
        Assert.Null(await template.GetForModificationAsync(item.ItemId, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => template.GetEquipmentAsync(item.ItemId, default).AsTask());
        var quote = await f.Services.GetRequiredService<IEquipmentUpgradeRuleService>()
            .QuoteReinforcementAsync(item with { SealFlag = 0 }, default);
        Assert.Equal(EquipmentReinforcementRejection.UnsupportedContent, quote.Rejection);
        const int box = 490001723;
        Assert.NotNull(await f.Services.GetRequiredService<IEquipmentQualityDefinitionSource>().FindAsync(box, default));
        Assert.Null(await f.Services.GetRequiredService<IEquipmentQualityRuleService>().RollAsync(item.ItemId, box, 456789, default));
    }

    [SkippableFact]
    public async Task Missing_materials_cannot_advance_making_progress()
    {
        using var f = Create();
        await f.Seed(101, 10087140, 1);
        var refusal = await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f));
        Assert.Equal(OpeningRejection.MissingMaterial, refusal.Reason);
        Assert.Equal(1, f.Count(10087140));
        Assert.Equal(0, Read(f, 0));
    }

    [SkippableFact]
    public async Task Full_equipment_bag_preserves_the_drawing_materials_and_progress()
    {
        using var f = Create();
        const int drawing = 10087140;
        var plan = await Supply(f, drawing);
        var product = Assert.Single(plan.Produced).ItemId;
        for (var slot = 9; slot < 41; slot++)
            await f.SeedCore(slot, StackableItemCore.Create(1, product, 10000 + slot));
        Assert.Equal(32, f.Count(product));

        var refusal = await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f));
        Assert.Equal(OpeningRejection.NoRoom, refusal.Reason);
        Assert.Equal(1, f.Count(drawing));
        Assert.Equal(32, f.Count(product));
        foreach (var cost in plan.Required)
            Assert.Equal(cost.Count, AccountMaterialCatalog.ContainsItem(cost.ItemId) ? f.SharedCount(cost.ItemId) : f.Count(cost.ItemId));
        Assert.Equal(0, Read(f, 0));
    }

    // A release sweep is opt-in. Pass one expected drawing ID per line, independent of the
    // current parser so a silently rejected template cannot disappear from the denominator.
    [SkippableFact]
    public async Task Equipment_drawing_manifest_commits_exact_costs_and_one_product_per_row()
    {
        var manifest = Environment.GetEnvironmentVariable("DFO_ITEM_MAKING_MANIFEST");
        Skip.If(string.IsNullOrWhiteSpace(manifest), "Set DFO_ITEM_MAKING_MANIFEST for the offline archive sweep.");
        var ids = File.ReadLines(manifest!).Select(int.Parse).ToArray();
        Assert.NotEmpty(ids);
        Assert.Equal(ids.Length, ids.Distinct().Count());
        var failures = new List<string>();
        using var archive = new PvfArchiveProvider(new PvfContentOptions());
        var placements = new PvfItemPlacementDefinitionSource(archive);
        var recipes = new PvfRecipeContentSource(archive);
        var packages = new PvfPackageOpeningDefinitionSource(archive, new PvfCeraShopDefinitionSource(archive), placements);
        using var output = new StreamWriter(manifest + ".results", false) { AutoFlush = true };
        // A base bag has 32 unlocked equipment slots. Keep room for every result in this batch.
        foreach (var batch in ids.Chunk(24))
        {
            using var f = new ShopFixture(s =>
            {
                s.AddSingleton(archive);
                s.AddSingleton<IItemPlacementDefinitionSource>(placements);
                s.AddSingleton<IRecipeContentSource>(recipes);
                s.AddSingleton<IPackageOpeningDefinitionSource>(packages);
            }, useArchive: true);
            f.SetLevel(86);
            f.Sql("INSERT INTO character_expert_job(character_id,expert_job_type,expert_job_exp) VALUES(1,3,50000)");
            foreach (var id in batch)
            {
                try
                {
                    var plan = await Supply(f, id);
                    // Exercise every row at its own level, independent of the previous row's gains.
                    var skill = plan.ItemMaking!;
                    SetPoints(f, ItemMakingRuleService.Category(skill.Category), (skill.Level - 1) * 20);
                    var product = Assert.Single(plan.Produced).ItemId;
                    var count = f.Count(product);
                    var result = await Craft(f);
                    Assert.Equal(product, Assert.Single(result.Inventory.Rewards).ItemId);
                    Assert.Equal(count + 1, f.Count(product));
                    Assert.Equal(0, f.Count(id));
                    foreach (var cost in plan.Required)
                        Assert.Equal(0, AccountMaterialCatalog.ContainsItem(cost.ItemId) ? f.SharedCount(cost.ItemId) : f.Count(cost.ItemId));
                    var piece = Assert.Single(result.Inventory.Updates.Where(x => x.Core.ItemId == product)).Core;
                    if (plan.ItemMaking!.RollReinforcement) Assert.InRange((int)piece.ReinforcementLevel, 4, 12);
                    else Assert.Equal(0, piece.ReinforcementLevel);
                    output.WriteLine($"{id} OK {product} {piece.ReinforcementLevel}");
                }
                catch (Exception ex)
                {
                    failures.Add($"{id} {ex.GetType().Name} {ex.Message}");
                    output.WriteLine(failures[^1]);
                }
            }
        }
        Assert.True(failures.Count == 0, $"{failures.Count} failures: {string.Join("; ", failures.Take(8))}");
    }

    private static void SetPoints(ShopFixture f, byte category, int points) =>
        f.InTransaction(() =>
        {
            f.Services.GetRequiredService<IItemMakingProgressStore>()
                .WriteAsync(f.Session.CharacterId, category, points, default).GetAwaiter().GetResult();
            return true;
        });

    private static int Read(ShopFixture f, byte category) =>
        f.InTransaction(() => f.Services.GetRequiredService<IItemMakingProgressStore>()
            .ReadAsync(f.Session.CharacterId, category, default).GetAwaiter().GetResult());

    private static async Task Send(ShopFixture f, bool fresh) =>
        await EffectRequestTransport.Send(f, new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 7)
            { InboundOrdinal = fresh ? 1 : 2, SequenceIsFresh = fresh }, 101, 0, 1));

    private static Task<RecipeCraftReceipt> Craft(ShopFixture f) =>
        OpeningDomainTestDriver.Recipe(f, f.Session, new(BusinessInventorySpace.Consumable, 36), 1);

    private static ShopFixture Create()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        var f = new ShopFixture(s => s.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>(),
            useArchive: true);
        f.SetLevel(86);
        return f;
    }

    private static async Task<RecipePlan> Supply(ShopFixture f, int drawing, int? cubes = null)
    {
        var plan = Assert.IsType<RecipePlan>(await f.Services.GetRequiredService<IRecipeContentSource>()
            .GetAsync(drawing, default));
        Assert.NotNull(plan.ItemMaking);
        var placements = f.Services.GetRequiredService<IItemPlacementDefinitionSource>();
        var indices = new Dictionary<BusinessInventorySpace, int>();
        await f.Seed(101, drawing, 1);
        foreach (var cost in plan.Required.GroupBy(x => x.ItemId))
        {
            var count = cost.Sum(x => x.Count);
            if (AccountMaterialCatalog.ContainsItem(cost.Key))
                await f.SeedShared(cost.Key, cost.Key == 3037 ? cubes ?? count : count);
            else
            {
                var placement = Assert.IsType<ItemPlacement>(await placements.GetAsync(cost.Key, default));
                var space = placement.Destination.Space;
                var index = indices.GetValueOrDefault(space);
                indices[space] = index + 1;
                await f.Seed(A21InventoryLayout.ToGameSlot(new(space, index)).Index, cost.Key, count, placement.ItemKind);
            }
        }
        return plan;
    }
}
