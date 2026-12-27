using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.CompoundItem;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

/// <summary>Fictional plans against the actual transaction, equipment and command paths, without requiring a PVF.</summary>
public sealed class RecipeCompositionTests
{
    private const int Drawing = 1287, Blade = 3000, Target = 3001, Offering = 3002, Stone = 3244, Stack = 6000, Refund = 7300;
    private static readonly BusinessSlot Primary = new(BusinessInventorySpace.CarriedEquipment, 0);
    private static readonly BusinessSlot Secondary = new(BusinessInventorySpace.CarriedEquipment, 1);
    private static readonly RecipePlan Ordinary = new([new(Stone, 25)], [new(Stack, 3)])
    {
        SingleAttempt = true, Broadcast = true,
        Chance = new(0, [new(Refund, 2)], false) { SuccessPerMillion = 1 },
    };

    private static readonly RecipePlan Fusion = Ordinary with
    {
        Required = [new(Offering, 1), new(Stone, 25), new(Blade, 1)],
        Produced = [new(Target, 1)],
        EquipmentChange = new(null, false, "weapon", 1) { RemovesEnchanting = true, PrimaryItemId = Blade },
        Chance = new(2500, [new(Refund, 2)], true),
    };

    [Theory]
    [InlineData("free", "trade")]
    [InlineData("free", "free")]
    [InlineData("account", "sealing")]
    [InlineData("sealing", "free")]
    public void Free_input_exception_does_not_lift_other_binding_restrictions(string source, string target)
    {
        var definition = new EquipmentDefinition(20, 20, 2, "weapon", 45) { AttachType = source };
        var refusal = Assert.Throws<OpeningRejectedException>(() =>
            RecipeEquipmentConversion.Resolve(Blade, definition, Target, definition with { AttachType = target }));
        Assert.Equal(OpeningRejection.UnsupportedContent, refusal.Reason);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task A_one_in_a_million_stack_recipe_settles_and_announces_only_once_on_replay(int roll, bool won)
    {
        var rolls = new Rolls(roll);
        using var f = Fixture(Ordinary with { GoldCost = 234 }, rolls);
        await Seed(f, copies: 2);

        await EffectRequestTransport.Send(f, new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 7)
            { InboundOrdinal = 1, SequenceIsFresh = true }, 101, 0, 1));
        await EffectRequestTransport.Send(f, new CompoundItemRequest(new GameMessageMetadata(1, 0x19, 0, 7)
            { InboundOrdinal = 2, SequenceIsFresh = false }, 101, 0, 1));

        var receipt = Assert.IsType<RecipeCraftReceipt>(Assert.Single(f.Sender.Messages.OfType<CompoundItemResponse>()).Receipt);
        Assert.Equal(99766, f.Gold);
        Assert.Equal(f.Gold, receipt.GoldAfter);
        Assert.Equal(won ? Stack : Refund, Assert.Single(receipt.Inventory.Rewards).ItemId);
        Assert.Equal(won ? 3 : 0, f.Count(Stack));
        Assert.Equal(won ? 0 : 2, f.Count(Refund));
        Assert.Equal(1, f.Count(Drawing));
        Assert.Equal(35, f.Count(Stone));
        Assert.Equal(won ? 1 : 0, Announcements(f));
        Assert.Equal(1, rolls.Count);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task Mastery_discount_and_progress_require_success_even_when_failure_has_no_reward(int roll, bool won)
    {
        var plan = Ordinary with
        {
            Required = [new(3134, 25)], Produced = [new(Target, 1)],
            Chance = Ordinary.Chance! with { FailOutputs = [] }, ItemMaking = new("weapon", 1)
        };
        using var f = Fixture(plan, new(roll));
        f.Sql("INSERT INTO character_item_making_progress(character_id,category,points) VALUES(1,0,20)");
        await f.Seed(101, Drawing, 1);
        await f.Seed(140, 3134, 30, 3);
        var receipt = await Craft(f);

        Assert.Equal(won ? 1 : 0, receipt.MaterialsSaved);
        Assert.Equal(won ? 6 : 5, f.Count(3134));
        if (won) Assert.InRange((int)Assert.IsType<ItemMakingChange>(receipt.ItemMaking).Gain, 1, 2);
        else Assert.Null(receipt.ItemMaking);
        Assert.Equal(20 + (receipt.ItemMaking?.Gain ?? 0), Progress(f));
        Assert.Equal(won, (await Read(f, Primary))?.ItemId == Target);
        Assert.Equal(won ? 1 : 0, Announcements(f));
        Assert.Equal(0, f.Count(Drawing));
    }

    [Theory]
    [InlineData(249999, true)]
    [InlineData(250000, false)]
    public async Task Fusion_consumes_the_other_piece_and_protects_the_primary_uid(int roll, bool won)
    {
        using var f = Fixture(Fusion with { GoldCost = 700 }, new(roll));
        await Seed(f, BladeState());
        var uid = Uid(f);
        var receipt = await Craft(f);
        Assert.Equal(99300, f.Gold);
        Assert.Equal(f.Gold, receipt.GoldAfter);
        Assert.Equal(won ? Primary : (BusinessSlot?)null, receipt.Upgraded);
        Assert.Contains(Secondary, receipt.Inventory.Cleared);
        Assert.Contains(receipt.Consumed, x => x.Slot == Secondary && x.ItemId == Offering && x.Count == 1);
        Assert.DoesNotContain(receipt.Consumed, x => x.Slot == Primary);
        Assert.Equal(won ? 1 : 0, Progress(f));
        Assert.Equal(won ? 1 : 0, Announcements(f));
        Assert.Equal(0, f.Count(Drawing));
        Assert.Equal(5, f.Count(Stone));
        Assert.Equal(won ? 0 : 2, f.Count(Refund));

        TestGameplay.Run(f.Services, () => f.Services.GetRequiredService<ICharacterContainerDomainService>().Clear(f.Session.CharacterId));
        f.Select(1);
        Assert.Equal(uid, Uid(f));
        Assert.Null(await Read(f, Secondary));
        Assert.Equal(won ? BladeState() with { ItemId = Target, Durability = 60, EnchantCardId = 0, EnchantUpgradeCount = 0 }
            : BladeState(), await Read(f, Primary));
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(1, 9)]
    [InlineData(999999, 9)]
    public async Task Adjustment_uses_a_second_millionth_draw_and_can_clear_only_forging(int roll, int level)
    {
        var rolls = new Rolls(0, roll);
        using var f = Fixture(Adjusted(), rolls);
        await Seed(f, BladeState());
        await Craft(f);
        Assert.Equal(2, rolls.Count);
        Assert.Equal(BladeState() with { Attribute = (byte)level, GenuineUpgrade = 0, ItemId = Target, Durability = 60 },
            await Read(f, Primary));
    }

    [Fact]
    public async Task Failed_adjustment_uses_only_the_success_roll_and_leaves_the_primary_unchanged()
    {
        var rolls = new Rolls(250000);
        using var f = Fixture(Adjusted(), rolls);
        await Seed(f, BladeState());
        var receipt = await Craft(f);

        Assert.Equal(1, rolls.Count);
        Assert.Null(receipt.Upgraded);
        Assert.Equal(BladeState(), await Read(f, Primary));
        Assert.Null(await Read(f, Secondary));
        Assert.Equal(2, f.Count(Refund));
    }

    [Theory]
    [InlineData("missing-amp-table")]
    [InlineData("incomplete-row")]
    [InlineData("invalid-offering")]
    [InlineData("locked-offering")]
    [InlineData("ambiguous-offering")]
    [InlineData("ambiguous-primary")]
    [InlineData("duplicate-template")]
    [InlineData("invalid-return")]
    [InlineData("invalid-rate")]
    public async Task Invalid_combinations_refuse_before_drawing_or_debiting(string reason)
    {
        var plan = Adjusted(reason == "incomplete-row");
        plan = reason switch
        {
            "ambiguous-primary" => plan with { EquipmentChange = plan.EquipmentChange! with { PrimaryItemId = null } },
            "duplicate-template" => plan with { Required = [new(Blade, 2), new(Stone, 25)] },
            "invalid-return" => plan with { Chance = plan.Chance! with { FailOutputs = [new(Blade, 2)] } },
            "invalid-rate" => plan with { Chance = plan.Chance! with { SuccessPerMillion = 1_000_001 } },
            _ => plan
        };
        var rolls = new Rolls();
        using var f = Fixture(plan, rolls);
        var original = reason == "missing-amp-table" ? BladeState() with { AmplifyType = 2, AmplifyValue = 9 } : BladeState();
        await Seed(f, original);
        if (reason == "invalid-offering") await f.SeedCore(10, OtherState() with { RandomOptionState = 1 });
        if (reason == "locked-offering") await f.SeedCore(10, OtherState() with { EquipmentLockId = 1 });
        if (reason == "ambiguous-offering") await f.SeedCore(11, OtherState());
        await Assert.ThrowsAsync<OpeningRejectedException>(() => Craft(f));
        Assert.Equal(0, rolls.Count);
        Assert.Equal(original, await Read(f, Primary));
        Assert.Equal(Offering, (await Read(f, Secondary))?.ItemId);
        Assert.Equal(30, f.Count(Stone));
        Assert.Equal(1, f.Count(Drawing));
        Assert.Equal(0, Progress(f));
        Assert.Equal(0, Announcements(f));
    }

    [Fact]
    public async Task A_refund_write_failure_rolls_back_the_offering_and_all_costs()
    {
        var rolls = new Rolls(250000);
        using var f = Fixture(Adjusted(), rolls);
        await Seed(f, BladeState());
        var uid = Uid(f);
        f.Sql("CREATE TRIGGER reject_refund BEFORE INSERT ON item_slots BEGIN SELECT RAISE(ABORT,'refund-test'); END");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Craft(f));
        Assert.Contains("refund-test", error.ToString());
        Assert.Equal(1, rolls.Count);
        Assert.Equal(uid, Uid(f));
        Assert.Equal(BladeState(), await Read(f, Primary));
        Assert.Equal(OtherState(), await Read(f, Secondary));
        Assert.Equal(1, f.Count(Drawing));
        Assert.Equal(30, f.Count(Stone));
        Assert.Equal(0, f.Count(Refund));
        Assert.Equal(0, Progress(f));
        Assert.Equal(0, Announcements(f));
    }

    private static RecipePlan Adjusted(bool incomplete = false)
    {
        var rows = new int[32 * 32];
        for (var row = 0; row < 32; row++) rows[row * 32 + 9] = 1_000_000;
        rows[7 * 32 + 8] = 1;
        rows[7 * 32 + 9] = incomplete ? 999998 : 999999;
        return Fusion with
        {
            EquipmentChange = new(new(false, [.. rows], []), true, "weapon", 1) { PrimaryItemId = Blade }
        };
    }

    private static int Progress(ShopFixture f) =>
        f.Scalar("SELECT COALESCE(sum(points),0) FROM character_item_making_progress WHERE character_id=1 AND category=0");
    private static int Announcements(ShopFixture f) =>
        f.Scalar("SELECT count(*) FROM domain_events WHERE event_type='broadcast.recipe-craft'");
    private static int Uid(ShopFixture f) => f.Scalar("SELECT core_uid FROM item_slots WHERE owner_scope='character' "
        + "AND owner_id=1 AND list_type=0 AND slot_index=9");
    private static InventoryItemCoreState BladeState() => StackableItemCore.Create(1, Blade, 1234) with
    {
        Durability = 45, Attribute = 7, GenuineUpgrade = 3, EnchantCardId = 567, EnchantUpgradeCount = 1
    };
    private static InventoryItemCoreState OtherState() => StackableItemCore.Create(1, Offering, 1235) with { Durability = 45 };
    private static async Task Seed(ShopFixture f, InventoryItemCoreState? primary = null, int copies = 1)
    {
        await f.Seed(101, Drawing, copies);
        await f.Seed(140, Stone, 30 * copies, 3);
        if (primary is null) return;
        await f.SeedCore(9, primary);
        await f.SeedCore(10, OtherState());
    }

    private static async ValueTask<InventoryItemCoreState?> Read(ShopFixture f, BusinessSlot slot)
    {
        var bound = f.Services.GetRequiredService<IBusinessInventorySlotDomainService>().Get(f.Session.CharacterId, slot);
        return (await bound.Container.GetAsync(bound.Slot.Index, default))?.Snapshot.ToCore();
    }
    private static Task<RecipeCraftReceipt> Craft(ShopFixture f) =>
        OpeningDomainTestDriver.Recipe(f, f.Session, new(BusinessInventorySpace.Consumable, 36), 1);

    private static ShopFixture Fixture(RecipePlan plan, Rolls rolls)
    {
        var content = new OpeningContent();
        foreach (var id in new[] { Target, Offering })
            content.Items[id] = new(id, new(1, 1, new(BusinessInventorySpace.CarriedEquipment, 0, 47))
                { WorldClass = ItemWorldClass.Equipment }, 60, false, [], null, true);
        content.Items[Refund] = new(Refund, new(2, 1000, new(BusinessInventorySpace.Consumable, 0, 35)), 0, false, [], null, true);
        return new ShopFixture(services =>
        {
            services.AddSingleton<IRecipeContentSource>(new Recipes(plan));
            services.AddSingleton<IEquipmentDefinitionSource>(new Equipment());
            services.AddSingleton<IRecipeChanceRollSource>(rolls);
            services.AddSingleton<IItemMakingDefinitionSource>(new Making());
            services.AddSingleton<IPackageOpeningDefinitionSource>(content);
            services.AddSingleton<IItemPlacementDefinitionSource>(content);
            services.AddSingleton<IItemUseRuleDefinitionSource>(content);
        });
    }

    private sealed class Making : IItemMakingDefinitionSource
    {
        public ItemMakingTable Load() => new([new(0, 1), new(20, 1), new(40, 1)], 1, 1, 3,
            ImmutableDictionary<int, ItemMakingUpgrade>.Empty);
    }

    private sealed class Recipes(RecipePlan plan) : IRecipeContentSource
    {
        public ValueTask<RecipePlan?> GetAsync(int id, CancellationToken ct) => ValueTask.FromResult(id == Drawing ? plan : null);
    }

    private sealed class Equipment : IEquipmentDefinitionSource
    {
        public ValueTask<int> InitializeAsync(CancellationToken ct) => ValueTask.FromResult(0);
        public ValueTask<EquipmentDefinition?> GetEquipmentAsync(int id, CancellationToken ct) =>
            ValueTask.FromResult<EquipmentDefinition?>(id switch
            {
                Blade => new(85, 90, 6, "weapon", 45) { AttachType = "trade" },
                Offering => new(85, 90, 6, "ring", 45) { AttachType = "trade" },
                Target => new(85, 90, 6, "weapon", 60) { AttachType = "trade" },
                _ => null,
            });
    }

    private sealed class Rolls(params int[] values) : IRecipeChanceRollSource
    {
        public int Count { get; private set; }
        public int Next() => throw new InvalidOperationException("Expected millionth precision.");
        public int NextMillion() => values[Count++];
    }
}
