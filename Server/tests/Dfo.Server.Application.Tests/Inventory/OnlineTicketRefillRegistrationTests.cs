using System.Reflection;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Scheduling;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Abstractions.World.BossTower;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Inventory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

/// <summary>
/// The online ticket refill and the first-login refill batch must agree on which tickets are online.
/// </summary>
/// <remarks>
/// Before one registration declared both, the batch kept its own list of ticket ids. A mode added to
/// one side only would have had its ticket granted twice a day, or left to a period nobody refilled.
/// </remarks>
[Trait("Category", "Unit")]
public sealed class OnlineTicketRefillRegistrationTests
{
    private static readonly DailyRefillRule Tau = Rule(690001556);
    private static readonly DailyRefillRule SouthernDale = Rule(2680738);
    private static readonly DailyRefillRule BossTower = Rule(2749110);
    private static readonly DailyRefillRule JewelryBattle = Rule(9361);

    [Fact]
    public async Task Production_wiring_schedules_each_mode_and_declares_exactly_its_ticket()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new ApplicationModule().ConfigureServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton<Dfo.Server.Abstractions.Configuration.IDailyResetRuleService>(new Scheduling.OnlineExpiredItemScheduleTests.SixOClock());
        services.AddSingleton(Unused<IBossTowerTicketDomainService>());
        services.AddSingleton(Unused<ISouthernDaleDomainService>());
        services.AddSingleton(Unused<ITauKingdomDomainService>());
        services.AddSingleton(Unused<IJewelryBattleDomainService>());
        services.AddSingleton<IJewelryBattleContentSource>(new BattleTickets());
        services.AddSingleton(Unused<IBossTowerContentSource>());
        services.AddSingleton(Unused<ISouthernDaleContentSource>());
        services.AddSingleton(Unused<ITauKingdomContentSource>());
        services.AddSingleton(Unused<IKronosTicketRefillDomainService>());
        services.AddSingleton(Unused<ITownDefinitionSource>());
        services.AddSingleton(Unused<IEquipmentSlotDefinitionSource>());
        services.AddSingleton(Unused<IDungeonDefinitionSource>());
        services.AddSingleton<IDungeonAdmissionDefinitionSource>(new Headers());
        services.AddSingleton<IItemPlacementDefinitionSource>(new Placements(new(3, 99, new(BusinessInventorySpace.Material, 0, 55))));
        await using var provider = services.BuildServiceProvider();

        var jobs = provider.GetServices<ScheduledTaskRegistration>()
            .Where(x => x.HandlerType.IsGenericType && x.HandlerType.GetGenericTypeDefinition() == typeof(OnlineTicketRefillJob<>))
            .ToDictionary(x => x.Id, x => x.HandlerType.GetGenericArguments()[0]);
        Assert.Equal(new Dictionary<string, Type>
        {
            ["boss-tower.ticket-refill.online"] = typeof(IBossTowerTicketDomainService),
            ["southern-dale.ticket-refill.online"] = typeof(ISouthernDaleDomainService),
            ["tau-kingdom.ticket-refill.online"] = typeof(ITauKingdomDomainService),
            ["kronos.ticket-refill.online"] = typeof(IKronosTicketRefillDomainService),
        }, jobs);

        var selection = provider.GetServices<OnlineTicketRefillRegistration>().OrderBy(x => x.SelectionOrder).ToArray();
        Assert.Equal(new[] { "tau-kingdom.ticket-refill.online", "southern-dale.ticket-refill.online",
                "boss-tower.ticket-refill.online", "kronos.ticket-refill.online", "jewelry-battle.ticket-refill.selection" },
            selection.Select(x => x.TaskId));
        Assert.Equal(jobs.Keys.Order(), selection[..^1].Select(x => x.TaskId).Order());
        Assert.All(selection[..^1], entry => Assert.IsAssignableFrom(jobs[entry.TaskId], entry.Service));
        Assert.IsAssignableFrom<IJewelryBattleDomainService>(selection[^1].Service);

        // Every other item keeps the ordinary period.
        var rules = provider.GetRequiredService<IDailyRefillRuleService>();
        var tickets = await rules.IndependentTicketIdsAsync(default);
        Assert.Equal(new[] { 9001, 9002, 9003, 9004, 9005, JewelryBattle.ItemId }.Order(), tickets.Order());
        Assert.DoesNotContain(Tau.ItemId, tickets);
        Assert.DoesNotContain(SouthernDale.ItemId, tickets);
        Assert.DoesNotContain(BossTower.ItemId, tickets);
        Assert.DoesNotContain(490003590, tickets);
        Assert.DoesNotContain(3037, tickets);
        Assert.Equal(6, provider.GetServices<IOnlineRefilledTicketRule>().Count());
    }

    /// <summary>A ticket nobody declared is an ordinary refill, even one of the known ticket ids.</summary>
    [Fact]
    public async Task Only_declared_tickets_use_the_independent_period()
    {
        var reset = new Scheduling.OnlineExpiredItemScheduleTests.SixOClock();
        var undeclared = new DailyRefillRuleService(reset, []);
        Assert.Empty(await undeclared.IndependentTicketIdsAsync(default));

        var declared = new DailyRefillRuleService(reset, [new Ticket(9001)]);
        Assert.Equal(9001, Assert.Single(await declared.IndependentTicketIdsAsync(default)));
    }

    [Fact]
    public async Task An_added_mode_gets_a_reset_job_a_selection_capability_and_an_independent_period_from_one_registration()
    {
        var services = new ServiceCollection();
        services.AddSingleton<AddedMode>();
        services.AddSingleton<Dfo.Server.Abstractions.Configuration.IDailyResetRuleService>(new Scheduling.OnlineExpiredItemScheduleTests.SixOClock());
        services.AddOnlineTicketRefill<AddedMode, AddedMode>("added.ticket-refill.online", 3, "RefillAddedTicket");
        await using var provider = services.BuildServiceProvider();
        var selection = Assert.Single(provider.GetServices<OnlineTicketRefillRegistration>());
        var job = Assert.Single(provider.GetServices<ScheduledTaskRegistration>());
        Assert.Equal(selection.TaskId, job.Id);
        Assert.Equal(typeof(OnlineTicketRefillJob<AddedMode>), job.HandlerType);
        Assert.Same(provider.GetRequiredService<AddedMode>(), selection.Service);
        Assert.Equal(9001, await Assert.Single(provider.GetServices<IOnlineRefilledTicketRule>()).TicketItemIdAsync(default));
    }

    [Fact]
    public async Task One_header_supplies_both_the_online_id_and_the_actual_entry_cost()
    {
        var ticket = new DungeonRequiredItem(8500091, 2, true);
        var tickets = new DungeonTicketRuleService(new Headers(_ => Header(4112, [ticket])),
            new Placements(new(2, 0, new(BusinessInventorySpace.Consumable, 0, 55))));
        Assert.Equal(ticket.ItemId, await tickets.ItemIdAsync(4112, default));
        Assert.Equal(ticket, await tickets.ReadAsync(4112, default));
        var rules = new KronosDungeonRuleService(Unused<ITownDefinitionSource>(), Unused<IItemPlacementRuleService>(),
            new(new Headers(d => Header(d, [d == 4112 ? ticket : new(8500092, 3, true)])), new Placements()), 3, 6);
        Assert.Equal(ticket.ItemId, await rules.TicketItemIdAsync(default));
        Assert.Equal(8500092, await rules.GuildTicketItemIdAsync(default));
        Assert.Equal(ticket with { AllowSharedMaterial = false },
            Assert.Single((await rules.AdmissionForAsync(4112, default))!.RequiredItemsOverride!));
        Assert.Equal(3, Assert.Single((await rules.AdmissionForAsync(4113, default))!.RequiredItemsOverride!).Count);
    }

    [Fact]
    public async Task A_broken_or_ambiguous_declaration_cannot_issue_or_consume_a_ticket()
    {
        var ticket = new DungeonRequiredItem(9005, 1, true);
        DungeonAdmissionDefinition?[] broken =
        [
            null, Header(100, []), Header(3700, [ticket]), Header(100, [ticket, ticket]),
            Header(100, [ticket with { ItemId = 0 }]), Header(100, [ticket with { Count = 0 }]),
            Header(100, [ticket with { Consume = false }]), Header(100, [ticket]) with { EventRequiredItems = [ticket] },
        ];
        foreach (var invalid in broken)
        {
            var rules = new DungeonTicketRuleService(new Headers(_ => invalid), Unused<IItemPlacementDefinitionSource>());
            Assert.Equal(0, await rules.ItemIdAsync(100, default));
        }
        var pair = new KronosDungeonRuleService(Unused<ITownDefinitionSource>(), Unused<IItemPlacementRuleService>(),
            new(new Headers(id => Header(id, [ticket])), new Placements()), 3, 6);
        Assert.Null(await pair.AdmissionForAsync(4112, default));
        Assert.Null(await pair.AdmissionForAsync(4113, default));
        Assert.Empty(await pair.TicketRefillsAsync(default));
        Assert.Equal(0, await pair.TicketItemIdAsync(default));
        Assert.Equal(0, await pair.GuildTicketItemIdAsync(default));
    }

    [Fact]
    public async Task Tickets_must_be_carried_stackables_and_a_cancelled_read_can_be_retried()
    {
        var basic = new ItemPlacement(3, 99, new(BusinessInventorySpace.Material, 0, 55));
        ItemPlacement[] invalid =
        [
            basic with { WorldClass = ItemWorldClass.Equipment }, basic with { ItemId = 101 },
            basic with { Destination = new(BusinessInventorySpace.SharedMaterial, 0, 55) },
            basic with { ItemKind = 13 }, basic with { ItemKind = 2 },
            basic with { StackLimit = -1 }, basic with { IsTowerPotion = true },
        ];
        foreach (var placement in invalid)
        {
            var rule = new DungeonTicketRuleService(new Headers(), new Placements(placement));
            Assert.Null(await rule.ReadAsync(3700, default));
        }
        var tickets = new DungeonTicketRuleService(new Headers(), new Placements(basic));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tickets.ReadAsync(3700, new(true)).AsTask());
        Assert.Equal(9001, await tickets.ItemIdAsync(3700, default));
    }

    [Fact]
    public async Task Tower_materials_do_not_belong_to_the_ordinary_ticket_inventory()
    {
        var headers = new Headers(d => Header(d, [new(6515, 1, true)]));
        var raw = new ItemPlacement(3, 999, new(BusinessInventorySpace.Material, 0, 55));
        var tickets = new DungeonTicketRuleService(headers, new Placements(raw));
        Assert.Null(await tickets.ReadAsync(3505, default));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(3700)]
    [InlineData(3505)]
    [InlineData(4112)]
    [InlineData(4113)]
    [InlineData(4131)]
    public async Task Account_materials_in_an_ordinary_archive_band_cannot_be_refilled_or_spent(int dungeonId)
    {
        foreach (var material in AccountMaterialCatalog.Definitions)
        {
            var headers = new Headers(d => Header(d, [new(material.ItemId, 1, true)]));
            var raw = new ItemPlacement(material.ItemKind, 999, new(BusinessInventorySpace.Material, 0, 55));
            var tickets = new DungeonTicketRuleService(headers, new Placements(raw));
            Assert.Equal(0, await tickets.ItemIdAsync(dungeonId, default));
            Assert.Null(await tickets.ReadAsync(dungeonId, default));
        }
    }

    private static DungeonAdmissionDefinition Header(int id, IReadOnlyList<DungeonRequiredItem> items) =>
        new(id, "synthetic.dgn", 1, false, null, false, items, [], true, 1);

    private sealed class AddedMode : IOnlineTicketRefillDomainService, IOnlineRefilledTicketRule
    {
        public ValueTask<int> TicketItemIdAsync(CancellationToken ct) => ValueTask.FromResult(9001);
        public ValueTask<bool> RefillOnlineTicketAsync(Dfo.Server.Data.World.SelectedSessionIdentity session, CancellationToken ct) => throw new NotSupportedException();
    }

    private static DailyRefillRule Rule(int itemId) =>
        new(itemId, 1, DateTimeOffset.MaxValue, DailyRefillMode.Add, 1, 1,
            new(BusinessInventorySpace.Consumable, 0, 56));

    private sealed record Ticket(int ItemId) : IOnlineRefilledTicketRule
    {
        public ValueTask<int> TicketItemIdAsync(CancellationToken ct) => ValueTask.FromResult(ItemId);
    }

    private sealed class Headers(Func<int, DungeonAdmissionDefinition?>? read = null) : IDungeonAdmissionDefinitionSource
    {
        public ValueTask<DungeonAdmissionDefinition?> GetAdmissionAsync(int dungeonId, CancellationToken ct)
        {
            if (read is not null) return ValueTask.FromResult(read(dungeonId));
            var item = dungeonId switch { 3700 => 9001, 100 => 9002, 3505 => 9003, 4112 => 9004, 4113 => 9005, _ => 0 };
            return ValueTask.FromResult<DungeonAdmissionDefinition?>(Header(dungeonId, [new(item, 1, true)]));
        }
    }

    private sealed class Placements(ItemPlacement? placement = null) : IItemPlacementDefinitionSource
    {
        public ValueTask<ItemPlacement?> GetAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult<ItemPlacement?>(placement ?? new(2, 99, new(BusinessInventorySpace.Consumable, 0, 56)));
    }

    private sealed class BattleTickets : IJewelryBattleContentSource
    {
        public JewelryBattleContent Load() => new(JewelryBattle.ItemId, 1, 3, null, 343,
            new Dictionary<int, int> { [1] = 2 }, new Dictionary<int, int> { [1] = 345 });
    }

    /// <summary>Other dependencies are outside ticket identity lookup.</summary>
    private static T Unused<T>() where T : class => DispatchProxy.Create<T, UnusedProxy>();

    public class UnusedProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException($"{targetMethod?.Name} is outside this test.");
    }
}
