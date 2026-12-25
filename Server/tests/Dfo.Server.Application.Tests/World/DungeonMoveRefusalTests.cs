using System.Collections.Immutable;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Tests.World;

/// <summary>
/// What each kind of run decides about a room change: the reason it refuses under the run lock, which refusal wins when
/// several apply, what an accepted move leaves behind, and what is already refused while the target room is prepared.
/// </summary>
[Trait("Category", "Unit")]
public sealed class DungeonMoveRefusalTests
{
    private const int DefenseMap = 900;
    private const int WestGatekeeper = 110274;
    private const int EastGatekeeper = 110273;
    private static readonly DateTimeOffset Start = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly CharacterId Leader = new(71);
    private static readonly CharacterId Member = new(72);
    private static readonly MazeCell A = new(0, 0);
    private static readonly MazeCell B = new(1, 0);
    private static readonly MazeCell C = new(2, 0);
    private static readonly MazeCell D = new(3, 0);
    private static readonly MazeCell Outside = new(9, 9);
    private static readonly SeaChasePlan Chase = new(FailureCell: B, SuccessCell: C, [51, 52], ReviveOnLanding: true, HiddenBossCell: new(0, 1));
    private static readonly HerasTrialPlan Trial = new(D,
        ImmutableDictionary<MazeCell, HerasTrialGate>.Empty.Add(A, new(Exit: B, Target: C, ExperienceBonusPercent: 30)), TimeSpan.FromSeconds(60));
    private static readonly DungeonRunMode LostLand = new DungeonRunMode.LostLand(new(60, 1200, TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(2), [new(A, D)], []));

    public static TheoryData<string> CommitRefusals => new(Refusals.Keys);

    /// <summary>Each entry sets one refusal up and submits the move; the key's first word is the expected reason.</summary>
    private static readonly Dictionary<string, Action<Bench>> Refusals = new()
    {
        ["NoRun"] = bench => bench.Commit(B),
        ["YundyRunSingleTrack"] = bench => { bench.Enter(Kind(new DungeonRunMode.YundyRun(null!))); bench.Commit(B); },
        ["YundyRunSingleTrack before NotLeader"] = bench =>
        { bench.Enter(Kind(new DungeonRunMode.YundyRun(null!))); bench.Commit(B, who: Member); },
        ["LostLandEnded before NotLeader"] = bench =>
        { bench.Enter(Kind(LostLand)); bench.Clock.Now += TimeSpan.FromSeconds(60); bench.Commit(B, who: Member); },
        ["LostLandEnded for the item"] = bench =>
        { bench.Enter(Kind(LostLand)); bench.Clock.Now += TimeSpan.FromSeconds(60); bench.Commit(C, DungeonMoveCause.LostLandItem); },
        ["LaboratoryRoomLocked while uncleared, before NotLeader"] = bench =>
        { bench.Enter(Laboratory(defenseMap: 1), monsters: 1); bench.Commit(B, who: Member); },
        ["LaboratoryRoomLocked in the cleared defense room"] = bench =>
        { bench.Enter(Laboratory(defenseMap: 100)); bench.Commit(B); },
        ["NotLeader before RunChanged"] = bench => { bench.Enter(Plain()); bench.Commit(B, who: Member, runId: DungeonRunId.New()); },
        ["RunChanged before RoomVersionChanged"] = bench =>
        { bench.Enter(Plain()); bench.Commit(B, runId: DungeonRunId.New(), version: 9); },
        ["RoomVersionChanged before ActorDeathPending"] = bench =>
        { bench.Enter(Plain(), monsters: 1); bench.Runs.TryClaimActorDeath(Leader, 1); bench.Commit(B, version: 9); },
        ["ActorDeathPending before HerasTrialGate"] = bench =>
        {
            bench.Enter(Kind(new DungeonRunMode.HerasTrial(Trial)), monsters: 1);
            bench.Runs.TryClaimActorDeath(Leader, 1);
            bench.Commit(B);
        },
        ["ClearConditionsMet before HerasTrialGate"] = bench =>
        {
            bench.Enter(Kind(new DungeonRunMode.HerasTrial(Trial)) with
                { ClearConditions = [new(DungeonClearConditionKind.HuntMonster, [1], 1)] }, monsters: 1);
            bench.OpenClear();
            bench.Commit(B);
        },
        ["HerasTrialGate while uncleared"] = bench =>
        { bench.Enter(Kind(new DungeonRunMode.HerasTrial(Trial)), monsters: 1); bench.Commit(B); },
        ["HerasTrialGate without the trap, before NotAdjacent"] = bench =>
        { bench.Enter(Kind(new DungeonRunMode.HerasTrial(Trial))); bench.Commit(D); },
        ["GothicPartyNextRoomNotReady while uncleared"] = bench =>
        { bench.Enter(Kind(new DungeonRunMode.GothicParty(new(1, 1))), monsters: 1); bench.Commit(B); },
        ["GothicPartyNextRoomNotReady backwards"] = bench =>
        { bench.Enter(Kind(new DungeonRunMode.GothicParty(new(1, 1)))); bench.Walk(B); bench.Commit(A); },
        ["GothicPartyNextRoomNotReady before NotAdjacent"] = bench =>
        { bench.Enter(Kind(new DungeonRunMode.GothicParty(new(1, 1)))); bench.Commit(C); },
        ["SeaChaseOpening without a result"] = bench => { bench.Enter(SeaChase()); bench.Commit(B); },
        ["SeaChaseOpening before the leader has loaded"] = bench =>
        { bench.Enter(SeaChase(), ready: false); bench.Commit(C, DungeonMoveCause.SeaChaseResult); },
        ["OutsideSeaChaseOpening"] = bench =>
        { bench.Enter(SeaChase()); bench.Land(); bench.Commit(D, DungeonMoveCause.SeaChaseResult); },
        ["SeaChaseHiddenBossWarp before the leader has loaded"] = bench =>
        { bench.EnterChaseBossRoom(monsters: 1); bench.Commit(Chase.HiddenBossCell); },
        ["SeaChaseHiddenBossWarp once cleared"] = bench =>
        { bench.EnterChaseBossRoom(monsters: 0); bench.Ready(); bench.Commit(Chase.HiddenBossCell); },
        ["WarpRoomNotCleared"] = bench =>
        { bench.Enter(Plain() with { Warps = Warp(A, D) }, monsters: 1); bench.Commit(D); },
        ["NotAdjacent before Disconnected"] = bench => { bench.Enter(Plain()); bench.Commit(Outside); },
        ["Disconnected"] = bench => { bench.Enter(Plain()); bench.Commit(new(0, 1)); },
        ["Disconnected in the lost land, however far"] = bench => { bench.Enter(Kind(LostLand)); bench.Commit(Outside); },
        ["InvalidLostLandDestination without a map"] = bench =>
        { bench.Enter(Kind(LostLand)); bench.Commit(new(0, 1), DungeonMoveCause.LostLandItem); },
        ["InvalidLostLandDestination outside the maze"] = bench =>
        { bench.Enter(Kind(LostLand)); bench.Commit(Outside, DungeonMoveCause.LostLandItem); },
        ["SealedTreasureGate before MechanismBlocksClear"] = bench =>
        {
            bench.Enter(Maze(3557, new DungeonRunMode.Plain(DungeonRunKind.SealedTreasure), [new(2, 1), new(2, 2)]), blocked: true);
            bench.Commit(new(2, 2));
        },
        ["CamlannGatekeepersAlive before MechanismBlocksClear"] = bench =>
        { bench.Enter(Camlann(), blocked: true); bench.Commit(B); },
        ["CamlannGatekeepersAlive with one gatekeeper down"] = bench =>
        { bench.Enter(Camlann(), codes: [WestGatekeeper]); bench.Kill(1); bench.Commit(B); },
        ["ThreeKingdomsBossGate before MechanismBlocksClear"] = bench =>
        {
            bench.Enter(Maze(ThreeKingdomsDungeonRuleService.GuildCastle, new DungeonRunMode.Plain(DungeonRunKind.ThreeKingdoms), [A, B]),
                blocked: true);
            bench.Commit(B);
        },
        ["MechanismBlocksClear before PreparedCellMismatch"] = bench =>
        { bench.Enter(Plain(), blocked: true); bench.Commit(B, prepared: DungeonCellSeed.CompleteEmpty(A, 100)); },
        ["PreparedCellMismatch"] = bench => { bench.Enter(Plain()); bench.Commit(B, prepared: DungeonCellSeed.CompleteEmpty(C, 102)); },
        ["IncompleteCell"] = bench => { bench.Enter(Plain()); bench.Commit(B, unprepared: true); },
    };

    [Theory]
    [MemberData(nameof(CommitRefusals))]
    public void Commit_refuses_for_this_reason_and_leaves_the_run_as_it_was(string refusal) => TestGameplay.Run(() =>
    {
        var bench = new Bench();
        Refusals[refusal](bench);
        Assert.Null(bench.Result);
        Assert.Equal(refusal.Split(' ')[0], bench.Reason);
        Assert.Equal(bench.Before?.RoomVersion, bench.Runs.Find(Leader)?.RoomVersion);
        Assert.Equal(bench.Before?.EntryRevision, bench.Runs.Find(Leader)?.EntryRevision);
        Assert.Equal(bench.Before?.CurrentCell, bench.Runs.Find(Leader)?.CurrentCell);
        Assert.Equal(bench.Before?.ModeState, bench.Runs.Find(Leader)?.ModeState);
        Assert.Equal(bench.Before?.VisitedCells.Count, bench.Runs.Find(Leader)?.VisitedCells.Count);
    });

    [Fact]
    public async Task A_sprung_trap_carries_the_party_to_its_target_and_spends_the_gate() => await TestGameplay.RunAsync(async () =>
    {
        var bench = new Bench();
        bench.Enter(Kind(new DungeonRunMode.HerasTrial(Trial)));
        await bench.SpringTrapAsync();
        bench.Commit(Outside);
        Assert.Equal("HerasTrialGate", bench.Reason);

        bench.Commit(Trial.Gates[A].Exit, prepared: DungeonCellSeed.CompleteEmpty(C, 102));
        Assert.Equal(C, bench.Result!.CurrentCell);
        var state = Assert.IsType<DungeonRunModeState.HerasTrial>(bench.Runs.Find(Leader)!.ModeState);
        Assert.Null(state.Pending);
        Assert.Equal([A], state.UsedGates);
        Assert.Equal(30, state.ExperienceBonusPercent);
        Assert.Equal(Start + Trial.BuffDuration, state.BuffExpiresAt);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_chase_result_lands_the_whole_party_once_and_revives_it(bool succeeded) => TestGameplay.Run(() =>
    {
        var bench = new Bench();
        var run = bench.Enter(SeaChase());
        Assert.NotNull(bench.Runs.TryMarkParticipantDead(Member, run.RunId, run.RoomVersion));
        bench.Commit(succeeded ? Chase.SuccessCell : Chase.FailureCell, DungeonMoveCause.SeaChaseResult);
        var landed = bench.Runs.Find(Leader)!;
        Assert.Equal(succeeded, Assert.IsType<DungeonRunModeState.SeaChase>(landed.ModeState).Succeeded);
        Assert.Empty(landed.DeadParticipants);
        Assert.Empty(landed.ReadyParticipants);
        Assert.Equal(run.RoomVersion + 1, landed.RoomVersion);

        // The same result again still names the opening room.
        bench.Commit(Chase.SuccessCell, DungeonMoveCause.SeaChaseResult, version: run.RoomVersion);
        Assert.Equal("RoomVersionChanged", bench.Reason);
        Assert.Equal(landed.RoomVersion, bench.Runs.Find(Leader)!.RoomVersion);
    });

    [Fact]
    public void The_hidden_boss_and_the_lost_land_are_reached_without_an_adjoining_door() => TestGameplay.Run(() =>
    {
        var chase = new Bench();
        chase.EnterChaseBossRoom(monsters: 1);
        chase.Ready();
        chase.Commit(Chase.HiddenBossCell);
        Assert.Equal(Chase.HiddenBossCell, chase.Result!.CurrentCell);

        var land = new Bench();
        land.Enter(Kind(LostLand));
        land.Commit(D);
        Assert.Equal(D, land.Result!.CurrentCell);
        land.Commit(B, DungeonMoveCause.LostLandItem);
        Assert.Equal(B, land.Result!.CurrentCell);
    });

    [Fact]
    public void Killing_both_gatekeepers_opens_the_last_room() => TestGameplay.Run(() =>
    {
        var bench = new Bench();
        bench.Enter(Camlann(), codes: [WestGatekeeper, EastGatekeeper]);
        bench.Kill(1);
        bench.Kill(2);
        bench.Commit(B);
        Assert.Equal(B, bench.Result!.CurrentCell);
    });

    [Fact]
    public async Task A_staged_chase_landing_leaves_nothing_behind_when_the_party_changes_before_it_commits() => await TestGameplay.RunAsync(async () =>
    {
        var bench = new Bench();
        bench.Enter(SeaChase());
        await using (var transaction = bench.Scope.Begin())
        {
            bench.Commit(Chase.SuccessCell, DungeonMoveCause.SeaChaseResult);
            Assert.Equal(C, bench.Result!.CurrentCell);
            Assert.Null(bench.Runs.Find(Leader)!.ModeState);
            TestParties.Leave(bench.Runs, Member);
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await transaction.CommitAsync(default));
        }
        var after = bench.Runs.Find(Leader)!;
        Assert.Equal(A, after.CurrentCell);
        Assert.Equal(0, after.RoomVersion);
        Assert.Null(after.ModeState);
    });

    public static TheoryData<string> PreparationRefusals => new(Preparations.Keys);

    /// <summary>The run, the requested cell, the expected failure and how many rooms were built before it was known.</summary>
    private static readonly Dictionary<string, (DungeonLayout Layout, MazeCell Target, DungeonMoveFailure Failure, int Built)> Preparations = new()
    {
        ["a cell outside the maze"] = (Plain(), Outside, DungeonMoveFailure.CellNotFound, 0),
        ["a cell without a door"] = (Plain(), new(0, 1), DungeonMoveFailure.Disconnected, 0),
        ["a cell without a usable map"] = (Plain(noMapAt: B), B, DungeonMoveFailure.NoCompatibleMap, 0),
        ["an uncleared trial room"] = (Kind(new DungeonRunMode.HerasTrial(Trial)), B, DungeonMoveFailure.StateRejected, 0),
        ["an uncleared Kronos room, before its door"] =
            (Kind(new DungeonRunMode.Kronos(new(1, 1))), new(0, 1), DungeonMoveFailure.StateRejected, 0),
        ["an uncleared Kronos room outside the maze"] =
            (Kind(new DungeonRunMode.Kronos(new(1, 1))), Outside, DungeonMoveFailure.CellNotFound, 0),
        ["the concealed port boss room"] = (Maze(BattleshipGraciaRuleService.Port,
            new DungeonRunMode.BattleshipGracia(new(2026, 12, 25), false), [A, B]), B, DungeonMoveFailure.StateRejected, 0),
        ["the chase opening, through a door"] = (SeaChase(), C, DungeonMoveFailure.StateRejected, 0),
        ["the chase opening, elsewhere"] = (SeaChase(), D, DungeonMoveFailure.Disconnected, 0),
        // These are only known under the run lock, after the room was built.
        ["the single track"] = (Kind(new DungeonRunMode.YundyRun(null!)), B, DungeonMoveFailure.StateRejected, 1),
        ["an uncleared laboratory room"] = (Laboratory(defenseMap: 1), B, DungeonMoveFailure.StateRejected, 1),
        ["an uncleared gothic room"] = (Kind(new DungeonRunMode.GothicParty(new(1, 1))), B, DungeonMoveFailure.StateRejected, 1),
        ["the guarded Camlann boss room"] = (Camlann(), B, DungeonMoveFailure.StateRejected, 1),
    };

    [Theory]
    [MemberData(nameof(PreparationRefusals))]
    public async Task Preparation_reports_this_failure_after_building_only_what_it_needed(string request) =>
        await TestGameplay.RunAsync(async () =>
        {
            var (layout, target, failure, built) = Preparations[request];
            var bench = new Bench();
            var run = bench.Enter(layout, monsters: 1);
            Assert.Equal(new DungeonMoveAttempt(null, failure), await bench.Visits.TryMoveAsync(Leader, run, target, default));
            Assert.Equal(built, bench.Cells.Built.Count);
            Assert.Equal(run.RoomVersion, bench.Runs.Find(Leader)!.RoomVersion);
        });

    [Fact]
    public async Task Preparation_picks_a_carried_room_without_an_entrance() => await TestGameplay.RunAsync(async () =>
    {
        var heras = new Bench();
        heras.Enter(Kind(new DungeonRunMode.HerasTrial(Trial)));
        await heras.SpringTrapAsync();
        Assert.Equal(C, (await heras.Visits.TryMoveAsync(Leader, heras.Run, B, default)).Visit!.Run.CurrentCell);
        Assert.Equal([((MazeCell?)null, C)], heras.Maps.Asked);
        // Away from a gate the trial walks through ordinary doors.
        Assert.Equal(B, (await heras.Visits.TryMoveAsync(Leader, heras.Run, B, default)).Visit!.Run.CurrentCell);
        Assert.Equal(((MazeCell?)C, B), heras.Maps.Asked[^1]);

        var land = new Bench();
        land.Enter(Kind(LostLand));
        Assert.NotNull(await land.Visits.MoveByLostLandItemAsync(Leader, land.Run, B, default));
        Assert.Equal([((MazeCell?)null, B)], land.Maps.Asked);
        Assert.NotNull(await land.Visits.MoveAsync(Leader, land.Run, C, default));
        Assert.Equal(((MazeCell?)B, C), land.Maps.Asked[^1]);
    });

    [Fact]
    public async Task A_repeated_request_is_stale_and_builds_nothing() => await TestGameplay.RunAsync(async () =>
    {
        var bench = new Bench();
        var first = bench.Enter(Kind(LostLand));
        Assert.NotNull(await bench.Visits.MoveByLostLandItemAsync(Leader, first, C, default));
        Assert.Null(await bench.Visits.MoveByLostLandItemAsync(Leader, first, C, default));
        Assert.Equal(DungeonMoveFailure.StaleRun, (await bench.Visits.TryMoveAsync(Leader, first, B, default)).Failure);
        Assert.Single(bench.Cells.Built);
        Assert.Equal(1, bench.Run.RoomVersion);
    });

    private static DungeonLayout Plain(MazeCell? noMapAt = null) => Kind(DungeonRunMode.Ordinary, noMapAt);

    private static DungeonLayout Kind(DungeonRunMode mode, MazeCell? noMapAt = null) => Maze(98765, mode, [A, B, C, D], noMapAt);

    private static DungeonLayout Camlann() => Maze(4126, new DungeonRunMode.RoundTable(new(2026, 12, 25)), [A, B]);

    private static DungeonLayout Laboratory(int defenseMap) =>
        Kind(new DungeonRunMode.MoroLaboratory(defenseMap, 1, 60, new(1, 1)));

    private static DungeonLayout SeaChase() => Kind(new DungeonRunMode.SeaChase(Chase));

    private static ImmutableDictionary<MazeCell, MazeCell> Warp(MazeCell from, MazeCell to) =>
        ImmutableDictionary<MazeCell, MazeCell>.Empty.Add(from, to);

    /// <summary>A path from its first cell to its boss cell, with one doorless, mapless cell at (0, 1).</summary>
    private static DungeonLayout Maze(int dungeonId, DungeonRunMode mode, MazeCell[] path, MazeCell? noMapAt = null)
    {
        var cells = path.ToDictionary(cell => cell, cell => cell == noMapAt
            ? new DungeonCellDefinition(DungeonPathDirection.All, [], []) : DungeonCellDefinition.Fixed(100 + cell.X));
        cells.TryAdd(new(0, 1), mode is DungeonRunMode.SeaChase
            ? new(DungeonPathDirection.None, [150], []) : new(DungeonPathDirection.None, [], []));
        return new(dungeonId, 0, 10, 10, path[0], path[^1], 100 + path[0].X, 17, cells) { Mode = mode, ConsumesFatigue = false };
    }

    private sealed class Bench
    {
        private readonly RefusalLog log = new();

        public Bench()
        {
            Runs = TestParties.Runs(Scope, clock: Clock, entryLogger: log);
            Visits = DungeonVisitTestFactory.Create(Maps, Runs, TestRequired.Absent<IDungeonSelectionRuleService>(), Cells,
                TestRequired.Absent<ICharacterDungeonDifficultyDomainService>(),
                new DungeonDifficultyRuleService(TestRequired.NoDungeonAdmissions), TestRequired.Absent<ICharacterFatigueDomainService>());
        }

        public DomainTransactionScope Scope { get; } = TestRequired.TransactionScope();
        public ManualClock Clock { get; } = new();
        public RecordingMaps Maps { get; } = new();
        public RecordingCells Cells { get; } = new();
        public IDungeonRunDomainService Runs { get; }
        public DungeonVisitDomainService Visits { get; }
        public DungeonRunState Run => Runs.Find(Leader)!;
        public DungeonRunState? Before { get; private set; }
        public DungeonRunState? Result { get; private set; }
        public string? Reason => log.Reason;

        public DungeonRunState Enter(DungeonLayout layout, int monsters = 0, int[]? codes = null, bool ready = true, bool blocked = false)
        {
            DungeonRunParticipant[] party = [new(new(1), Leader, 0, true), new(new(2), Member, 1, false)];
            TestParties.EnsureEntryParty(Runs, party);
            Runs.PreparePartyEntry(party, layout, 0, Room(layout.StartCell, layout.StartRoomMapId, codes ?? [.. Enumerable.Repeat(61670, monsters)])
                with { MechanismBlocksClear = blocked }, DungeonRunId.New(), Start);
            if (ready) Ready();
            return Run;
        }

        public void Ready()
        {
            var run = Run;
            foreach (var participant in run.Participants)
                Assert.NotNull(Runs.TryMarkParticipantReady(participant.CharacterId, run.RunId, run.RoomVersion));
        }

        public void EnterChaseBossRoom(int monsters)
        {
            Enter(SeaChase());
            Land();
            Commit(D, prepared: Room(D, 103, [.. Enumerable.Repeat(61670, monsters)]));
            Assert.Equal(D, Result!.CurrentCell);
        }

        public void Land()
        {
            Commit(Chase.SuccessCell, DungeonMoveCause.SeaChaseResult);
            Assert.NotNull(Result);
        }

        public void Walk(MazeCell target)
        {
            Commit(target);
            Assert.NotNull(Result);
        }

        public void Kill(ushort sequence) => Assert.NotNull(Runs.CommitActorDeath(Runs.TryClaimActorDeath(Leader, sequence)!));

        public void OpenClear()
        {
            Kill(1);
            Assert.NotNull(Runs.TryOpenClear(Leader, Run.RunId, Run.RoomVersion));
        }

        public async Task SpringTrapAsync()
        {
            await using var lease = Scope.Begin();
            Assert.NotNull(((IHerasTrapDomainService)Runs.Service<IDungeonRunEntryDomainService>())
                .StageActivation(Leader, Run.RunId, Run.RoomVersion));
            await lease.CommitAsync(default);
        }

        public void Commit(MazeCell target, DungeonMoveCause cause = DungeonMoveCause.Door, CharacterId? who = null, DungeonRunId? runId = null,
            long? version = null, DungeonCellSeed? prepared = null, bool unprepared = false)
        {
            log.Reason = null;
            Before = Runs.Find(Leader);
            var run = runId ?? Before?.RunId ?? DungeonRunId.New();
            var room = version ?? Before?.RoomVersion ?? 0;
            var seed = unprepared ? null : prepared ?? DungeonCellSeed.CompleteEmpty(target, 100 + target.X + target.Y * 50);
            var actor = who ?? Leader;
            Result = Runs.TryMove(actor, run, room, target, seed, cause);
        }

        private static DungeonCellSeed Room(MazeCell cell, int map, int[] codes) => new(cell, map, 1,
            [.. codes.Select((code, index) => new DungeonCellActorState((ushort)(index + 1), new(code, 1, 0), false, false, []))], []);
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RefusalLog : ILogger<DungeonRunStore.EntryService>
    {
        public string? Reason { get; set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is IReadOnlyList<KeyValuePair<string, object?>> values)
                Reason = values.FirstOrDefault(value => value.Key == "Reason").Value as string;
        }
    }

    private sealed class RecordingMaps : IDungeonStructureRuleService
    {
        public List<(MazeCell? From, MazeCell Target)> Asked { get; } = [];
        public ValueTask<DungeonMapSelection> SelectMapAsync(DungeonLayout layout, MazeCell? from, MazeCell target, CancellationToken cancellationToken)
        {
            Asked.Add((from, target));
            return ValueTask.FromResult(layout.Cells[target].MapCandidates is [var map, ..]
                ? DungeonMapSelection.Selected(map) : DungeonMapSelection.Refused(DungeonMapSelectionFailure.NoCompatibleMap));
        }
        public ValueTask<DungeonDefinition?> GetDefinitionAsync(int dungeonId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public ValueTask<DungeonLayout?> ResolveAsync(int dungeonId, DungeonEntryFacts facts, int seed, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingCells : IDungeonCellFactory
    {
        public List<MazeCell> Built { get; } = [];
        public ValueTask<DungeonCellSeed> CreateAsync(DungeonCellCreationContext context, CancellationToken cancellationToken)
        {
            Built.Add(context.Cell);
            return ValueTask.FromResult(DungeonCellSeed.CompleteEmpty(context.Cell, context.MapId));
        }
    }
}
