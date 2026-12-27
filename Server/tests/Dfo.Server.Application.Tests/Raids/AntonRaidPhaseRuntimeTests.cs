using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Raids;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Raids;

public sealed class AntonRaidPhaseRuntimeTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 19, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    [Trait("Category", "Unit")]
    public void First_ready_announces_once_per_sortie_even_if_the_first_member_leaves_while_others_load()
    {
        static SelectedSessionIdentity Member(int id) => new(new(id), new(id), new($"raid:{id}"), 1, (ushort)id, 10200);
        static AntonRaidPhaseRuntime.Sortie StartRun(byte squad) =>
            new(DungeonRunId.New(), 210, squad, new Dictionary<CharacterId, SelectedSessionIdentity>());

        var empty = StartRun(1);
        var first = empty.WithReady(Member(3));
        Assert.Equal(AntonRaidParticipationKind.Ready, first.ReadyChangeSince(empty)!.Kind);
        Assert.Null(first.WithReady(Member(3)).ReadyChangeSince(first));
        var afterExit = first with { Participants = new Dictionary<CharacterId, SelectedSessionIdentity>() };
        var second = afterExit.WithReady(Member(1));
        Assert.Equal(AntonRaidParticipationKind.AdditionalReady, second.ReadyChangeSince(afterExit)!.Kind);
        var third = second.WithReady(Member(8));
        var delta = third.ReadyChangeSince(second)!;
        Assert.Equal(AntonRaidParticipationKind.AdditionalReady, delta.Kind);
        Assert.Equal(new CharacterId(8), Assert.Single(delta.Members));
        Assert.Equal(AntonRaidParticipationKind.Ready, StartRun(2).WithReady(Member(5)).ReadyChangeSince(null)!.Kind);
        Assert.Equal(AntonRaidParticipationKind.Ready, StartRun(1).WithReady(Member(8)).ReadyChangeSince(third)!.Kind);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Boss_clear_counts_from_the_value_already_set_by_a_pvf_trigger()
    {
        const int dungeon = 210;
        const uint hitSymbol = 50;
        const uint initialized = 100;
        var attackTime = TimeSpan.FromMinutes(40);
        var rules = new AntonRaidRules(10, 20, default, default, default, 0, 0, 0, 0, [attackTime])
        {
            Phases =
            [
                new([new(dungeon, AntonRaidMapStatus.Open, hitSymbol, 2, 5, 4, DungeonDifficulty.Normal)],
                    [new([new(AntonRaidConditionKind.Symbol, initialized, 0)],
                        [new(AntonRaidActionKind.SetSymbol, initialized, 1), new(AntonRaidActionKind.SetSymbol, hitSymbol, 1)])]),
            ],
        };
        var runtime = new AntonRaidPhaseRuntime(Guid.NewGuid(), 1, 0, 1, rules, null, Start, Start + attackTime, 4);

        Clear(runtime, dungeon, 1, Start);

        var snapshot = runtime.Snapshot();
        Assert.Equal(2u, snapshot.Symbols[hitSymbol]);
        Assert.Equal(AntonRaidMapStatus.Cleared, snapshot.Maps[dungeon]);
    }

    [PvfFact]
    public void First_stage_resets_without_extending_deadline_and_counts_both_legs()
    {
        using var archive = new PvfArchiveProvider(new PvfContentOptions());
        var rules = new PvfAntonRaidContentSource(archive).Load();
        Assert.Equal(28, rules.Phases[0].Triggers.Count);
        var runtime = new AntonRaidPhaseRuntime(Guid.NewGuid(), 1, 0, 1, rules, null, Start, Start.AddMinutes(40), 4);
        var deadline = runtime.Deadlines.Single();
        Assert.Equal(AntonRaidCombatDeadlineKind.Attack, deadline.Kind);
        Assert.False(runtime.HasCapacity(213, 1));
        Clear(runtime, 210, 4, Start);
        Assert.Equal(AntonRaidMapStatus.Hidden, runtime.Snapshot().Maps[210]);
        Assert.Equal(AntonRaidMapStatus.Closed, runtime.Snapshot().Maps[211]);
        var firstNavalOpening = runtime.Deadlines.Single(timer => timer.Key == 216 && timer.Kind == AntonRaidCombatDeadlineKind.ReservedMap);
        Assert.True(runtime.Advance(firstNavalOpening, Start.AddSeconds(20), 4));
        Assert.False(runtime.Advance(firstNavalOpening, Start.AddSeconds(20), 4));
        Assert.Equal(new[] { 1, 3 }, runtime.Deadlines.Where(timer => timer.Key == 216).Select(timer => (int)timer.TimerType).Order().ToArray());

        var failure = runtime.Deadlines.Single(timer => timer.Key == 212 && timer.TimerType == 1);
        Assert.True(runtime.Advance(failure, failure.At, 4));
        Assert.Null(runtime.Succeeded);
        Assert.True(runtime.HasCapacity(210, 1));
        Assert.False(runtime.HasCapacity(213, 1));
        Assert.Contains(deadline, runtime.Deadlines);

        Clear(runtime, 210, 4, failure.At);
        Clear(runtime, 213, 2, failure.At);
        Clear(runtime, 215, 1, failure.At);
        Assert.Null(runtime.Succeeded);
        Clear(runtime, 215, 1, failure.At);
        Assert.True(runtime.Succeeded);
        Assert.Empty(runtime.Deadlines);
    }

    [PvfFact]
    public void Second_stage_selects_three_hatcheries_and_finishes_after_five_heart_clears()
    {
        using var archive = new PvfArchiveProvider(new PvfContentOptions());
        var rules = new PvfAntonRaidContentSource(archive).Load();
        Assert.Equal(23, rules.Phases[1].Triggers.Count);
        Assert.Equal(5, rules.Buffs.Count);
        var runtime = new AntonRaidPhaseRuntime(Guid.NewGuid(), 1, 1, 1, rules, AntonRaidRuleService.ShieldFor(rules, 1), Start, Start.AddMinutes(40), 4);
        Assert.Equal(10_000u, runtime.Snapshot().Symbols[rules.Symbols["[BLACK VOLCANO BARRIER]"]]);
        Assert.False(runtime.HasCapacity(220, 1));
        var hatchery = runtime.Deadlines.Single(timer => timer.Key == 219);
        Assert.True(runtime.Advance(hatchery, hatchery.At, 4));
        var snapshot = runtime.Snapshot();
        Assert.Equal(3, rules.Hatcheries.Count(id => snapshot.Maps[id] == AntonRaidMapStatus.Open));
        Assert.Equal(AntonRaidMapStatus.Open, snapshot.Maps[(int)snapshot.InfectedMap]);

        runtime.StartSortie(DungeonRunId.New(), 218, 1, isTransfer: false);
        runtime.Sorties[1] = runtime.Sorties[1] with { UsedCoins = 3, BonusCoins = 2 };
        var hatcheryRun = DungeonRunId.New();
        runtime.StartSortie(hatcheryRun, (int)snapshot.InfectedMap, 1, isTransfer: true);
        var transferred = Assert.Single(runtime.Snapshot().Sorties);
        Assert.Equal(hatcheryRun.Value, transferred.Run);
        Assert.Equal(3, transferred.UsedCoins);
        Assert.Equal(2, runtime.Sorties[1].BonusCoins);
        var layout = new DungeonLayout((int)snapshot.InfectedMap, 0, 1, 1, default, default, 1, 1,
            new Dictionary<MazeCell, DungeonCellDefinition>());
        Assert.False(runtime.ApplyReportedShield(1, hatcheryRun, layout, default, 100, AntonRaidShieldOperation.Drain, hatchery.At, 4));
        Assert.True(runtime.ApplyReportedShield(1, hatcheryRun, layout, default, 1000, AntonRaidShieldOperation.Drain, hatchery.At, 4));
        runtime.Sorties.Remove(1);

        Clear(runtime, 219, 1, hatchery.At);
        Assert.All(rules.Hatcheries, id => Assert.Equal(AntonRaidMapStatus.Hidden, runtime.Snapshot().Maps[id]));
        Clear(runtime, 220, 4, hatchery.At);
        Assert.Null(runtime.Succeeded);
        Clear(runtime, 220, 1, hatchery.At);
        Assert.True(runtime.Succeeded);
        Assert.Empty(runtime.Deadlines);
    }

    [PvfFact]
    public void Volcano_open_state_survives_partial_recovery_until_full_and_is_scoped_to_the_attempt()
    {
        using var archive = new PvfArchiveProvider(new PvfContentOptions());
        var rules = new PvfAntonRaidContentSource(archive).Load();
        AntonRaidPhaseRuntime StartPhase() => new(Guid.NewGuid(), 1, 1, 1, rules,
            AntonRaidRuleService.ShieldFor(rules, 1), Start, Start.AddMinutes(40), 4);
        var phase = StartPhase();
        Assert.Equal(0u, phase.Snapshot().Symbols[111]);
        Assert.False(phase.HasShieldSymbol(111));
        Assert.True(phase.ApplyShield(7000, AntonRaidShieldOperation.Drain, Start, 4));
        Assert.Equal(0u, phase.Snapshot().Symbols[111]);
        Assert.True(phase.ApplyShield(2999, AntonRaidShieldOperation.Drain, Start, 4));
        Assert.Equal(0u, phase.Snapshot().Symbols[111]);
        phase = phase.Copy();
        Clear(phase, 218, 1, Start);
        Assert.Equal(1u, phase.Snapshot().Symbols[111]);
        Assert.Equal(0u, phase.Snapshot().Symbols[127]);
        Assert.Equal(1u, phase.Snapshot().Symbols[126]);
        Assert.Equal(0u, StartPhase().Snapshot().Symbols[111]);
        phase = phase.Copy();
        Assert.False(phase.ApplyShield(100, AntonRaidShieldOperation.Drain, Start, 4));
        var tick = phase.Deadlines.Single(t => t.Kind == AntonRaidCombatDeadlineKind.ShieldRecovery);
        Assert.True(phase.Advance(tick, tick.At, 4));
        Assert.Equal(110u, Assert.Single(phase.SymbolUpdates).Key);
        Assert.True(phase.ApplyShield(3000, AntonRaidShieldOperation.Set, tick.At, 4));
        Assert.Equal(1u, phase.Snapshot().Symbols[111]);
        Assert.True(phase.ApplyShield(9999, AntonRaidShieldOperation.Set, tick.At, 4));
        Assert.Equal(1u, phase.Snapshot().Symbols[111]);
        tick = phase.Deadlines.Single(t => t.Kind == AntonRaidCombatDeadlineKind.ShieldRecovery);
        Assert.True(phase.Advance(tick, tick.At, 4));
        Assert.Equal(0u, phase.Snapshot().Symbols[111]);
        Assert.Equal(0u, phase.Snapshot().Symbols[126]);
        Assert.Equal(1u, phase.Snapshot().Symbols[127]);
        Assert.True(phase.ApplyShield(10000, AntonRaidShieldOperation.Drain, tick.At, 4));
        Assert.Equal(1u, phase.Snapshot().Symbols[111]);
        tick = phase.Deadlines.Single(t => t.Kind == AntonRaidCombatDeadlineKind.ShieldRecovery);
        Clear(phase, 219, 1, tick.At);
        Assert.False(phase.Advance(tick, tick.At, 4));
    }

    [PvfFact]
    public void Volcano_shield_uses_the_raid_recovery_rule()
    {
        using var archive = new PvfArchiveProvider(new PvfContentOptions());
        var rules = new PvfAntonRaidContentSource(archive).Load();
        var barrier = Assert.IsType<AntonRaidShieldRule>(AntonRaidRuleService.ShieldFor(rules, 1));
        var runtime = new AntonRaidPhaseRuntime(Guid.NewGuid(), 1, 1, 1, rules, barrier, Start, Start.AddMinutes(40), 4);
        var opening = runtime.Deadlines.Single(timer => timer.Key == barrier.DungeonId);
        Assert.True(runtime.Advance(opening, opening.At, 4));

        Assert.True(runtime.ApplyShield(3000, AntonRaidShieldOperation.Drain, opening.At, 4));
        Assert.Equal(7000u, runtime.Snapshot().Symbols[barrier.Symbol]);
        var recovery = runtime.Deadlines.Single(timer => timer.Kind == AntonRaidCombatDeadlineKind.ShieldRecovery);
        Assert.Equal(opening.At.AddSeconds(1), recovery.At);
        Assert.Equal((uint)barrier.DungeonId, recovery.Key);
        Assert.True(runtime.Advance(recovery, recovery.At, 4));
        Assert.Equal(7000u + (uint)rules.InfectedShieldChargeRate, runtime.Snapshot().Symbols[barrier.Symbol]);

        Assert.True(runtime.ApplyShield(10_000, AntonRaidShieldOperation.Charge, recovery.At, 4));
        Assert.Equal(10_000u, runtime.Snapshot().Symbols[barrier.Symbol]);
    }

    [PvfFact]
    public void Energy_boss_deducts_the_large_battery_once_per_clear()
    {
        using var archive = new PvfArchiveProvider(new PvfContentOptions());
        var rules = new PvfAntonRaidContentSource(archive).Load();
        var barrier = Assert.IsType<AntonRaidShieldRule>(AntonRaidRuleService.ShieldFor(rules, 1));
        var runtime = new AntonRaidPhaseRuntime(Guid.NewGuid(), 1, 1, 1, rules, barrier, Start, Start.AddMinutes(40), 4);
        runtime.StartSortie(DungeonRunId.New(), 218, 1, false);
        Assert.True(runtime.Clear(runtime.Sorties[1], [new CharacterId(1)], Start, 4));
        Assert.False(runtime.Clear(runtime.Sorties[1], [new CharacterId(1)], Start, 4));
        Assert.Equal(7000u, runtime.Snapshot().Symbols[barrier.Symbol]);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Shield_rules_distinguish_spawn_reports_hatchery_effects_and_confirmed_clears()
    {
        var rules = new AntonRaidRules(2, 20, default, default, default, 0, 0, 0, 0, []) { Hatcheries = [221] };
        var cell = new MazeCell(1, 0);
        var battery = new DungeonObjectSpawn(cell, 459, 256, 18865, 100, 1, false);
        AntonRaidShieldDrain? Report(int dungeon, uint operand, AntonRaidShieldOperation operation = AntonRaidShieldOperation.Drain)
            => AntonRaidRuleService.ReportedShieldDrain(rules, dungeon, [battery], cell, operand, operation);

        Assert.Equal(new AntonRaidShieldDrain(100, cell), Report(218, 100));
        Assert.Null(Report(218, 100, AntonRaidShieldOperation.Charge));
        Assert.Null(Report(218, 3000));
        Assert.Equal(3000u, AntonRaidRuleService.ShieldDrainOnClear(218));
        Assert.Null(AntonRaidRuleService.ShieldDrainOnClear(221));
        Assert.Equal(new AntonRaidShieldDrain(500, null), Report(221, 500));
        Assert.Equal(new AntonRaidShieldDrain(1000, null), Report(221, 1000));
        Assert.Null(Report(221, 100));
        Assert.Null(Report(220, 500));
    }

    [PvfFact]
    public void Energy_drain_is_once_per_spawn_per_sortie_and_shared_across_squads()
    {
        using var archive = new PvfArchiveProvider(new PvfContentOptions());
        var rules = new PvfAntonRaidContentSource(archive).Load();
        var barrier = Assert.IsType<AntonRaidShieldRule>(AntonRaidRuleService.ShieldFor(rules, 1));
        var runtime = new AntonRaidPhaseRuntime(Guid.NewGuid(), 1, 1, 1, rules, barrier, Start, Start.AddMinutes(40), 4);
        var layout = new DungeonLayout(218, 0, 4, 5, new(3, 2), new(0, 2), 19123, 1,
            new Dictionary<MazeCell, DungeonCellDefinition>())
        {
            RandomObjects = [new(new(1, 0), 459, 256, 18865, 100, 1, false), new(new(1, 1), 459, 256, 58530, 100, 0, false)],
        };
        var first = DungeonRunId.New();
        runtime.StartSortie(first, 218, 1, false);
        runtime.StartSortie(DungeonRunId.New(), 218, 2, false);
        var cell = new MazeCell(1, 0);
        bool Drain(byte squad, MazeCell at, uint amount = 100, AntonRaidShieldOperation op = AntonRaidShieldOperation.Drain)
            => runtime.ApplyReportedShield(squad, runtime.Sorties[squad].Run, layout, at, amount, op, Start, 4);

        Assert.False(Drain(1, new(1, 1)));
        Assert.False(Drain(1, layout.StartCell));
        Assert.False(Drain(1, layout.BossCell, 3000));
        Assert.False(Drain(1, cell, 100, AntonRaidShieldOperation.Set));
        Assert.False(Drain(1, cell, 1000));
        var before = runtime.Copy();
        Assert.True(Drain(1, cell));
        Assert.False(Drain(1, cell));
        Assert.Equal(10000u, before.Snapshot().Symbols[barrier.Symbol]);
        Assert.True(before.ApplyReportedShield(1, first, layout, cell, 100, AntonRaidShieldOperation.Drain, Start, 4));
        Assert.True(Drain(2, cell));
        Assert.Equal(9800u, runtime.Snapshot().Symbols[barrier.Symbol]);
        runtime.StartSortie(DungeonRunId.New(), 218, 1, false);
        Assert.False(runtime.ApplyReportedShield(1, first, layout, cell, 100, AntonRaidShieldOperation.Drain, Start, 4));
        Assert.True(Drain(1, cell));
        Assert.True(runtime.Clear(runtime.Sorties[1], [new CharacterId(1)], Start, 4));
        Assert.False(Drain(1, layout.BossCell, 3000));
        Assert.Equal(6700u, runtime.Snapshot().Symbols[barrier.Symbol]);
        runtime.StartSortie(DungeonRunId.New(), 218, 1, false);
        Assert.True(runtime.ApplyShield(6700, AntonRaidShieldOperation.Drain, Start, 4));
        Assert.True(Drain(1, cell));
        var recovery = runtime.Deadlines.Single(timer => timer.Kind == AntonRaidCombatDeadlineKind.ShieldRecovery);
        Assert.True(runtime.Advance(recovery, recovery.At, 4));
        Assert.False(Drain(1, cell));
        Assert.Equal((uint)rules.ShieldChargeRate, runtime.Snapshot().Symbols[barrier.Symbol]);
    }

    private static void Clear(AntonRaidPhaseRuntime runtime, int dungeon, int count, DateTimeOffset now)
    {
        for (var index = 0; index < count; index++)
        {
            Assert.True(runtime.HasCapacity(dungeon, 1));
            var sortie = new AntonRaidPhaseRuntime.Sortie(DungeonRunId.New(), dungeon, 1,
                new Dictionary<CharacterId, Dfo.Server.Data.World.SelectedSessionIdentity>());
            runtime.Sorties.Add(1, sortie);
            Assert.True(runtime.Clear(sortie, [new CharacterId(1)], now, 4));
            runtime.Sorties.Remove(1);
        }
    }
}
