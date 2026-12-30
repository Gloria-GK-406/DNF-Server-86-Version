using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Events;

internal sealed class JewelryBattleRuleService(JewelryBattleOptions options, IItemPlacementRuleService items,
    IMaterialConsumptionRuleService materials, IDungeonDefinitionSource dungeons, ITownDefinitionSource towns,
    IJewelryBattleContentSource content)
    : IOnlineRefilledTicketRule
{
    internal const int NpcId = 20208;

    internal static TownNpcPlacement Entrance { get; } = new(2, 0, new(330, 339) { NpcId = NpcId }, FacesLeft: false);

    // Cashy stands in Seria's room; a content layout that makes that area something else has no place for her.
    internal async ValueTask<bool> CanPlaceEntranceAsync(CancellationToken ct) =>
        (await towns.GetAsync(Entrance.TownId, ct).ConfigureAwait(false))?.AreaAt(Entrance.AreaId) is { Kind: TownAreaKind.Gate };

    private static readonly TimeSpan Countdown = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ReportWindow = TimeSpan.FromSeconds(100);

    internal int TicketItemId => content.Load()?.TicketId ?? 0;
    public async ValueTask<int> TicketItemIdAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var id = TicketItemId;
        try { return id > 0 && await CanCarryAsync(id, ct).ConfigureAwait(false) ? id : 0; }
        catch (Exception error) when (error is IOException or InvalidDataException) { return 0; }
    }

    internal bool SendsDailyTicket => options.DailyTicketMail && content.Load() is not null;
    internal bool OwnsShop(int npcId) => npcId == NpcId;
    internal bool IsFragment(int itemId) => content.Load()?.FragmentId == itemId;
    internal bool SupportsDifficulty(uint difficulty) => difficulty <= 2;
    internal bool AllowsPlayAt(ItemUsePlace? place) => place == ItemUsePlace.SeriaRoom;
    internal bool SupportsReport(uint finish) => finish <= 1;
    internal bool IsProgressReport(uint finish) => finish == 0;
    internal ItemDeliveryGrant DailyTicket() => new(TicketItemId, 1);
    internal ItemDeliveryOptions MailOptions(string key, DateTimeOffset now) =>
        new(null, key) { MailExpiresAt = now.AddDays(15) };

    internal async ValueTask<ManagedEventAvailability> CheckAvailabilityAsync(CancellationToken ct)
    {
        try
        {
            if (content.Load() is not { } current || !await CanCarryAsync(current.TicketId, ct).ConfigureAwait(false))
                return new("PVF 缺少可携带的宝石争夺战悬赏令。");
            if (options.FragmentDropPercent > 0 && (current.FragmentId is not { } fragment
                || !await CanCarryAsync(fragment, ct).ConfigureAwait(false)))
                return new("PVF 缺少可携带的悬赏令碎片。");
            if (options.RewardsEnabled)
                foreach (var id in current.Milestones.Values.Prepend(current.CoinId))
                    if (!await CanCarryAsync(id, ct).ConfigureAwait(false))
                        return new("PVF 缺少可发放的宝石争夺战奖励。");
            return new(null);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new(error.Message);
        }
    }

    internal JewelryBattleStartStatus CheckAdmission(JewelryBattleProgress state, DateOnly day, DateTimeOffset now,
        bool activeSessionInWorld)
    {
        if (state.Run is { } active && now - active.StartedAt <= ReportWindow && activeSessionInWorld)
            return JewelryBattleStartStatus.Unavailable;
        if (content.Load() is not { } current) return JewelryBattleStartStatus.Unavailable;
        return Used(state, day) >= current.DailyLimit ? JewelryBattleStartStatus.DailyLimit : JewelryBattleStartStatus.Started;
    }

    internal IReadOnlyList<MaterialCost>? AdmissionCosts(IReadOnlyList<ItemReference>? held, DateTimeOffset now)
    {
        if (held is null || content.Load() is not { TicketCount: > 0 } current) return null;
        var remaining = current.TicketCount;
        var costs = new List<MaterialCost>();
        foreach (var item in held)
        {
            if (item.BusinessSlot is not { } slot || !OrdinaryBag(slot.Space) || item.Count <= 0
                || item.Snapshot.Lifetime.IsExpired(now) || !materials.IsConsumable(item, current.TicketId)) continue;
            var count = Math.Min(item.Count, remaining);
            costs.Add(new(slot, current.TicketId, count));
            remaining -= count;
            if (remaining == 0) return costs;
        }
        return null;
    }

    internal JewelryBattleProgress Admit(JewelryBattleProgress state, DateOnly day, JewelryBattleRun run) =>
        state with { AdmissionDay = day, UsedToday = Used(state, day) + 1, Run = run };

    // A21 computes the score locally. The report limits only bound the server payout.
    internal bool AcceptScore(JewelryBattleRun run, DateTimeOffset now, uint finish, uint partial, uint total)
    {
        var elapsed = now - run.StartedAt;
        return elapsed >= (IsProgressReport(finish) ? TimeSpan.Zero : Countdown) && elapsed <= ReportWindow
            && total >= run.Score && partial <= total && total <= Math.Min(300, 8 + 4 * Math.Floor(elapsed.TotalSeconds));
    }

    internal JewelryBattleView View(JewelryBattleProgress state, DateOnly day) => new(state.Completed, Used(state, day));

    internal (JewelryBattleProgress Progress, IReadOnlyList<ItemDeliveryGrant> Awards, int Coins) Settle(JewelryBattleProgress state,
        uint score)
    {
        var next = state with { Run = null, Completed = checked(state.Completed + 1) };
        if (!options.RewardsEnabled || content.Load() is not { } current) return (next, [], 0);

        var threshold = current.CoinsByScore.Keys.Where(value => score >= value).DefaultIfEmpty().Max();
        var coins = current.CoinsByScore.GetValueOrDefault(threshold);
        var awards = new List<ItemDeliveryGrant>(2);
        if (coins > 0) awards.Add(new(current.CoinId, coins));
        if (current.Milestones.TryGetValue(next.Completed, out var milestone)) awards.Add(new(milestone, 1));
        return (next, awards, coins);
    }

    internal bool CanDropFragment(MonsterDropContext context) =>
        options.FragmentDropPercent != 0 && context.RandomDropCount != 0 && context.MonsterRank is >= 0 and <= 3;

    internal async ValueTask<IReadOnlyList<RolledDrop>> DrawFragmentsAsync(MonsterDropContext context, int level, CancellationToken ct)
    {
        if (content.Load()?.FragmentId is not { } fragment
            || await dungeons.GetAsync(context.DungeonId, ct).ConfigureAwait(false) is not { } dungeon
            || !DungeonRecommendation.IsRecommended(dungeon, level))
            return [];

        const ulong fragmentSeed = 0x4A45_5745_4C46_5247UL;
        var seed = DropRandom.SeedFor(context.Seed, context.MapId, context.Cell.X, context.Cell.Y, context.ActorSequence)
            ^ fragmentSeed;
        var drops = new List<RolledDrop>();
        for (var round = 0; round < context.DrawMultipliers.For(DropDrawEntry.World); round++)
        {
            var random = new DropRandom(DropRandom.ForRound(seed, new(DropDrawEntry.World, round)));
            if (random.Hits(options.FragmentDropPercent, 100))
                drops.Add(new(fragment, 1, DropRarity.Rare, DropItemKind.Stackable));
        }
        return drops;
    }

    private async ValueTask<bool> CanCarryAsync(int id, CancellationToken ct) =>
        await items.PlacementForAsync(id, ct).ConfigureAwait(false) is
            { WorldClass: ItemWorldClass.Interchangeable, StackLimit: >= 0 } item
        && OrdinaryBag(item.Destination.Space)
        && ItemContainerAdmission.For(item.Destination.Space).Matches(item.AdmissionTraits);

    private static bool OrdinaryBag(BusinessInventorySpace space) =>
        space.IsCarriedItemSpace() && space != BusinessInventorySpace.TowerQuickSlot;

    private static int Used(JewelryBattleProgress state, DateOnly day) => state.AdmissionDay == day ? state.UsedToday : 0;
}
