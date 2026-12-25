using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.LimitedCube;
using Dfo.Server.Protocol.Game.TitleChange;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using CubeResult = Dfo.Server.Abstractions.Content.LimitedCubeResult;

namespace Dfo.Server.Application.Tests.Inventory;

/// <summary>
/// The in-place title constraints shared by CMD 0x03B0 and CMD 0x0152, run against both tickets with declared
/// content so that a retained field or a refusal cannot drift between the two.
/// </summary>
public sealed class InPlaceTitleChangeTests
{
    public enum Ticket { TitleChange, LimitedCube }
    public enum Block { EquipmentLock, SortLock, Expired }

    private const int TicketId = 71_000_001, Title = 71_000_011, OtherTitle = 71_000_012, Pile = 71_000_021,
        Undeclared = 71_000_031, ClearCube = 3037;
    private const short TicketSlot = 121, TitleSlot = 12;

    [Theory]
    [InlineData(Ticket.TitleChange, OtherTitle)]
    [InlineData(Ticket.LimitedCube, OtherTitle)]
    [InlineData(Ticket.LimitedCube, Title)] // The cube may draw the original template back.
    public async Task Only_the_template_of_the_title_changes(Ticket ticket, int result)
    {
        using var shop = await Shop(result);
        var before = (await Stored(shop, TitleSlot))!;

        await Send(shop, ticket, 1);

        Assert.Equal((true, (byte)0, result), Reply(shop, ticket));
        var messages = shop.Sender.Messages.ToList();
        Assert.True(messages.FindIndex(message => message is InventoryFullSnapshotMessage) is >= 0 and var refresh
            && refresh < messages.FindIndex(message => message is TitleChangeResponse or LimitedCubeResponse));
        Assert.Equal(before with { ItemId = result }, await Stored(shop, TitleSlot));
        Assert.Equal(1, shop.Count(TicketId));
        Assert.Equal(ticket == Ticket.LimitedCube ? 15 : 25, shop.SharedCount(ClearCube));
    }

    [Theory]
    [CombinatorialBlocks]
    public async Task A_locked_or_expired_piece_is_refused_without_any_debit(Ticket ticket, bool blockTicket, Block block)
    {
        using var shop = await Shop(OtherTitle);
        var expired = checked((int)shop.Clock.GetUtcNow().AddSeconds(-1).ToUnixTimeSeconds());
        await Change(shop, blockTicket ? TicketSlot : TitleSlot, item => block switch
        {
            Block.EquipmentLock => item with { EquipmentLockId = 1 },
            Block.SortLock => item with { SortLockFlag = 1 },
            _ => item with { ExpireTime = expired },
        });

        await RefusesUnchanged(shop, ticket, 0x13);
    }

    [Theory]
    [InlineData(Ticket.TitleChange, Pile, 0x11)]
    [InlineData(Ticket.TitleChange, Undeclared, 0x11)]
    [InlineData(Ticket.LimitedCube, Pile, 0x17)]
    [InlineData(Ticket.LimitedCube, Undeclared, 0x17)]
    public async Task A_result_that_cannot_take_the_original_slot_is_refused_without_any_debit(
        Ticket ticket, int result, byte errorCode)
    {
        using var shop = await Shop(result);
        await RefusesUnchanged(shop, ticket, errorCode);
    }

    [Theory]
    [InlineData(Ticket.TitleChange)]
    [InlineData(Ticket.LimitedCube)]
    public async Task A_failure_after_the_debit_rolls_back_the_ticket_the_materials_and_the_title(Ticket ticket)
    {
        using var shop = await Shop(OtherTitle);
        var before = await State(shop);
        // Fires only once the ticket has been debited, so the failure is known to follow the payment.
        shop.Sql($"CREATE TRIGGER reject_title BEFORE UPDATE ON items WHEN OLD.item_uid={before.Title!.ItemUid!.Value.Value} "
            + $"AND (SELECT count FROM item_slots WHERE owner_scope='character' AND list_type=0 AND slot_index={TicketSlot})=1 "
            + "BEGIN SELECT RAISE(ABORT, 'forced title failure'); END;");

        await Assert.ThrowsAsync<SqliteException>(async () => await Send(shop, ticket, 1));

        Assert.Equal(before, await State(shop));
        Assert.Empty(shop.Sender.Messages);

        shop.Sql("DROP TRIGGER reject_title");
        await Send(shop, ticket, 2);
        Assert.Equal((true, (byte)0, OtherTitle), Reply(shop, ticket));
        Assert.Equal(1, shop.Count(TicketId));
    }

    private static async Task RefusesUnchanged(ShopFixture shop, Ticket ticket, byte errorCode)
    {
        var before = await State(shop);
        await Send(shop, ticket, 1);
        Assert.Equal((false, errorCode, 0), Reply(shop, ticket));
        Assert.Equal(before, await State(shop));
    }

    private static async Task<ShopFixture> Shop(int result)
    {
        var shop = new ShopFixture(services =>
        {
            services.AddSingleton<IItemPlacementDefinitionSource>(provider => new Placements(
                provider.GetServices<INpcShopDefinitionSource>().OfType<NpcShopTestContent>().Single()));
            services.AddSingleton<ITitleChangeDefinitionSource>(new Changes(result));
            services.AddSingleton<ILimitedCubeDefinitionSource>(new Cubes(result));
        });
        await shop.SeedCore(TicketSlot, StackableItemCore.Create(3, TicketId, 2));
        await shop.SeedShared(ClearCube, 25);
        // Every field a title can store differs from its default, so one that stops being carried over is noticed.
        await shop.SeedCore(TitleSlot, new InventoryItemCoreState(1, Title, 4242, 0x45, 31, 1, 10008558, 2, 3, 44, 5,
            new(1, 2, 3, 4, 5), new(6, 7, 8, 9, 10),
            checked((int)shop.Clock.GetUtcNow().AddDays(30).ToUnixTimeSeconds()), 2, 101, 102, 103,
            new(1, 2, 3), new(4, 5, 6), new(7, 8, 9), 1, 2, 3, new(10, 11, 12), 4, 5, 2, 600, 7, 8, 9, 10, 0, 0)
            { AppearanceItemId = OtherTitle });
        await Change(shop, TitleSlot, item => item with { DisjointProhibited = true });
        return shop;
    }

    private static ValueTask Send(ShopFixture shop, Ticket ticket, ushort sequence) =>
        EffectRequestTransport.Send(shop, ticket == Ticket.TitleChange
            ? new TitleChangeRequest(new(1, 0x03B0, 0, sequence), TicketSlot, TitleSlot)
            : new LimitedCubeRequest(new(1, 0x0152, 0, sequence), TitleSlot, Title, TicketSlot));

    private static (bool Success, byte ErrorCode, int ResultItemId) Reply(ShopFixture shop, Ticket ticket)
    {
        if (ticket == Ticket.TitleChange)
        {
            var change = Assert.Single(shop.Sender.Messages.OfType<TitleChangeResponse>());
            return (change.Success, change.ErrorCode, change.ResultItemId);
        }
        var cube = Assert.Single(shop.Sender.Messages.OfType<LimitedCubeResponse>());
        return (cube.Success, cube.ErrorCode, cube.ResultItemId);
    }

    private static async Task<(ItemSnapshot? Ticket, ItemSnapshot? Title, int ClearCubes)> State(ShopFixture shop) =>
        (await Stored(shop, TicketSlot), await Stored(shop, TitleSlot), shop.SharedCount(ClearCube));

    private static Task<ItemSnapshot?> Stored(ShopFixture shop, short slot) =>
        InStorage(shop, slot, (_, item) => ValueTask.FromResult(item?.Snapshot));

    private static Task Change(ShopFixture shop, short slot, Func<ItemSnapshot, ItemSnapshot> change) =>
        InStorage(shop, slot, async (session, item) => (await session.UpdateAsync(item!, change, default)).Snapshot);

    private static async Task<ItemSnapshot?> InStorage(ShopFixture shop, short slot,
        Func<IItemDomainStoreSession, ItemReference?, ValueTask<ItemSnapshot?>> use) =>
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using var transaction = scope.Begin();
            var session = shop.Services.GetRequiredService<IItemDomainStore>().SessionIn(scope.Current!);
            var snapshot = await use(session, await session.GetAsync(
                ContainerId.ForCharacter(shop.Session.CharacterId, InventoryContainerType.Main), slot, default));
            await transaction.CommitAsync(default);
            return snapshot;
        });

    private sealed class CombinatorialBlocksAttribute : Xunit.Sdk.DataAttribute
    {
        public override IEnumerable<object[]> GetData(System.Reflection.MethodInfo testMethod) =>
            from ticket in Enum.GetValues<Ticket>()
            from blockTicket in new[] { true, false }
            from block in Enum.GetValues<Block>()
            select new object[] { ticket, blockTicket, block };
    }

    private sealed class Placements(IItemPlacementDefinitionSource inner) : IItemPlacementDefinitionSource
    {
        public ValueTask<ItemPlacement?> GetAsync(int itemId, CancellationToken cancellationToken) => itemId switch
        {
            TicketId => new(new ItemPlacement(3, 1000, new(BusinessInventorySpace.Material, 0, 55))),
            Title or OtherTitle => new(new ItemPlacement(1, 1, new(BusinessInventorySpace.CarriedEquipment, 0, 47))
                { WorldClass = ItemWorldClass.Equipment }),
            Pile => new(new ItemPlacement(2, 1000, new(BusinessInventorySpace.Consumable, 0, 55))),
            Undeclared => new((ItemPlacement?)null),
            _ => inner.GetAsync(itemId, cancellationToken),
        };
    }

    private sealed class Changes(int result) : ITitleChangeDefinitionSource
    {
        public ValueTask<TitleChangeDefinition?> FindAsync(int sourceItemId, CancellationToken cancellationToken) =>
            new(sourceItemId == TicketId ? new TitleChangeDefinition(TicketId,
                [new TitleChangeTargetDefinition(Title, 10_000, [new TitleChangeWeightedResult(result, 1)], [])]) : null);
    }

    private sealed class Cubes(int result) : ILimitedCubeDefinitionSource
    {
        public ValueTask<LimitedCubeDefinition?> FindAsync(int cubeItemId, CancellationToken cancellationToken) =>
            new(cubeItemId == TicketId ? new LimitedCubeDefinition(TicketId, [Title], [new LimitedCubeCost(ClearCube, 10)],
                [new CubeResult(result, 1, 1)]) : null);
    }
}
