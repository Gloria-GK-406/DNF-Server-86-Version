using System.Collections.Immutable;
using System.Reflection;
using Dfo.Server.Abstractions.Channel;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Activities;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Raids;
using Dfo.Server.Application.Sessions;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Application.Users;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game.SendChat;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Raids;

[Trait("Category", "Unit")]
public sealed class AntonRaidCombatClearTests
{
    private const int TestDungeonId = 210;
    private const uint TestHitSymbol = 10;

    [Fact]
    public void Removed_anton_lab_clear_entrypoints_and_switches_are_absent()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        Assert.DoesNotContain(typeof(IAntonRaidDomainService).GetMethods(all), m => m.Name == "TryLabClearAsync");
        Assert.DoesNotContain(typeof(AntonRaidDomainService).GetMethods(all), m => m.Name == "TryLabClearAsync");
        Assert.DoesNotContain(typeof(GameSendChatCommandHandler).GetMethods(all), m => m.Name == "ClearRaidAsync");
        Assert.DoesNotContain(typeof(GameSendChatCommandHandler).GetFields(all), f => f.Name == "LabAccounts");

        var ctorParameters = typeof(GameSendChatCommandHandler).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .SelectMany(ctor => ctor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .ToArray();
        Assert.DoesNotContain(typeof(IDungeonRunSettlementDomainService), ctorParameters);
        Assert.DoesNotContain(typeof(Dfo.Server.Protocol.Game.Dungeons.DungeonPartyRecipients), ctorParameters);
        Assert.DoesNotContain(typeof(Dfo.Server.Abstractions.Quests.IQuestQueryDomainService), ctorParameters);
    }

    [Fact]
    public Task Boss_kill_complete_clear_uses_death_timestamp_advances_phase_and_opens_reward_settlement() =>
        TestGameplay.RunAsync(async () =>
        {
            var f = new Fixture();
            var leader = f.Admit(1);
            var partner = f.Admit(2);
            var (raidNumber, run) = await f.EnterReadySortieAsync(leader, partner);

            var attackDeadline = Assert.Single(f.Raids.CombatDeadlines());
            var killTime = attackDeadline.At.AddSeconds(-1);
            // Advance clock to the deadline so a clock fallback would fail Clear(...); only death.OccurredAt can succeed.
            f.Clock.Now = attackDeadline.At;

            var death = new DungeonActorDeathClaim(leader.Session.CharacterId, run, new(run.CurrentCell, 1), 1, run.RunId)
            {
                OccurredAt = killTime,
            };

            await using (var clearTx = f.Transactions.Begin())
            {
                await f.Raids.CompleteClearAsync(death, [leader.Session, partner.Session], default);
                await clearTx.CommitAsync(default);
            }

            var combatChanged = f.Events.OfType<AntonRaidCombatChanged>().Last();
            Assert.Equal(AntonRaidMapStatus.Cleared, combatChanged.Snapshot.Maps[TestDungeonId]);
            Assert.Equal(1u, combatChanged.Snapshot.Symbols[TestHitSymbol]);
            Assert.Contains(run.RunId.Value, combatChanged.Ends);

            var concluded = Assert.Single(f.Events.OfType<AntonRaidPhaseConcluded>());
            Assert.True(concluded.Outcome.Succeeded);
            Assert.Equal(killTime, concluded.Outcome.EndedAt);
            Assert.Equal(
                [leader.Session.CharacterId, partner.Session.CharacterId],
                concluded.Outcome.Eligible.Select(member => member.CharacterId).ToArray());

            var settling = f.Raids.SettlementOf(leader.Session);
            Assert.Equal((concluded.Outcome.Instance, (byte)0), settling);
            var outcome = Assert.IsType<AntonRaidPhaseOutcome>(f.Raids.PhaseOutcome(concluded.Outcome.Instance, 0));
            Assert.Equal(killTime, outcome.EndedAt);

            var rewardSeed = new AntonRaidRewardSettlementSeed(
                outcome.Instance, outcome.Number, outcome.Phase, outcome.Succeeded, outcome.DeathCount,
                outcome.StartedAt, outcome.EndedAt, outcome.Audience,
                outcome.Eligible.Select(member => new AntonRaidRewardParticipant(member.AccountId, member.CharacterId, member.Squad, member.Role)).ToArray());
            var rewardSnapshot = Assert.IsType<AntonRaidRewardSnapshot>(f.Settlements.Begin(rewardSeed, killTime));
            Assert.Equal(AntonRaidRewardStage.Result, rewardSnapshot.Stage);
            Assert.Equal(2, rewardSnapshot.Seed.Eligible.Count);

            await using (var finishSettlementTx = f.Transactions.Begin())
            {
                Assert.NotNull(f.Raids.CompletePhaseSettlement(outcome.Instance, outcome.Phase));
                await finishSettlementTx.CommitAsync(default);
            }
            Assert.Equal(AntonRaidStage.Break, f.Raids.Find(200, raidNumber)!.Stage);
        });

    [Fact]
    public Task Boss_kill_complete_clear_rejects_missing_death_timestamp_without_clock_fallback() =>
        TestGameplay.RunAsync(async () =>
        {
            var f = new Fixture();
            var leader = f.Admit(1);
            var partner = f.Admit(2);
            var (_, run) = await f.EnterReadySortieAsync(leader, partner);
            var eventsBefore = f.Events.Count;

            var deathWithoutTimestamp = new DungeonActorDeathClaim(leader.Session.CharacterId, run, new(run.CurrentCell, 1), 1, run.RunId);
            await using var tx = f.Transactions.Begin();
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await f.Raids.CompleteClearAsync(deathWithoutTimestamp, [leader.Session, partner.Session], default));

            Assert.Equal(eventsBefore, f.Events.Count);
            Assert.Null(f.Raids.SettlementOf(leader.Session));
            Assert.Equal(AntonRaidMapStatus.Open, f.Raids.CombatSnapshot(leader.Session)!.Maps[TestDungeonId]);
        });

    [Fact]
    public Task Boss_kill_complete_clear_does_not_enforce_removed_lab_requireAll_gate() =>
        TestGameplay.RunAsync(async () =>
        {
            var f = new Fixture();
            var leader = f.Admit(1);
            var partner = f.Admit(2);
            var (_, run) = await f.EnterReadySortieAsync(leader, partner);
            var killTime = f.Clock.Now.AddSeconds(10);
            var death = new DungeonActorDeathClaim(leader.Session.CharacterId, run, new(run.CurrentCell, 1), 1, run.RunId)
            {
                OccurredAt = killTime,
            };

            // Only the leader is passed as a present participant (subset of run.Participants): normal boss clear still commits.
            await using (var clearTx = f.Transactions.Begin())
            {
                await f.Raids.CompleteClearAsync(death, [leader.Session], default);
                await clearTx.CommitAsync(default);
            }

            var concluded = Assert.Single(f.Events.OfType<AntonRaidPhaseConcluded>());
            Assert.True(concluded.Outcome.Succeeded);
            Assert.Equal(killTime, concluded.Outcome.EndedAt);
            Assert.Equal([leader.Session.CharacterId], concluded.Outcome.Eligible.Select(member => member.CharacterId).ToArray());
        });

    [Theory]
    [InlineData(19103, 221, 2, true, false)]
    [InlineData(19119, 222, 2, false, false)]
    [InlineData(19116, 223, 0, true, false)]
    [InlineData(19100, 224, 0, false, false)]
    [InlineData(19103, 221, 0, false, true)]
    [InlineData(19119, 222, 2, true, true)]
    public Task Hatchery_selection_after_energy_exit_keeps_squad_and_spent_coins(int room, int target, byte mode, bool bonus, bool solo) =>
        TestGameplay.RunAsync(async () =>
        {
            var f = new Fixture(room);
            var leader = f.Admit(1);
            var partner = f.Admit(2);
            var (_, energy) = await f.EnterReadySortieAsync(leader, partner, 218, solo);
            if (bonus)
            {
                await using var buff = f.Transactions.Begin();
                Assert.True(await f.Raids.UseCombatBuffAsync(leader.Session, 0, 1, [], default));
                await buff.CommitAsync(default);
            }
            await using (var revive = f.Transactions.Begin())
            {
                Assert.True(await f.Raids.StageRevivalAsync(energy, solo ? leader.Session.CharacterId : partner.Session.CharacterId, default));
                await revive.CommitAsync(default);
            }

            Assert.NotNull(f.Raids.HatcherySelection(leader.Session, target));
            var pending = f.Raids.CaptureHatcheryExit(leader.Session);
            await f.EndAsync(energy);
            var intent = Assert.IsType<DungeonEntryIntent>(f.Raids.Selection(leader.Session, target, pending));
            var context = new DungeonEntryContext(target, new DungeonEntryFacts(DungeonDifficulty.Normal, [], [], intent),
                RequestMode: mode, PracticeMode: 0, energy.Participants) { IsRaidChannel = true };
            DungeonEntryAttempt result;
            await using (var enter = f.Transactions.Begin())
            {
                result = await f.Raids.EnterAsync(context, default);
                Assert.NotNull(result.Entry);
                await enter.CommitAsync(default);
            }
            var sortie = Assert.Single(f.Raids.CombatSnapshot(leader.Session)!.Sorties);
            Assert.Equal(target, sortie.DungeonId);
            Assert.Equal(1, sortie.UsedCoins);
            Assert.NotEqual(energy.RunId.Value, sortie.Run);
            Assert.Equal(solo ? 1 : 2, result.Entry.Visits.Count);
            Assert.All(result.Entry.Visits.Values, visit => Assert.Equal(sortie.Run, visit.Run.RunId.Value));
            var run = result.Entry.Visits[leader.Session.CharacterId].Run;
            await f.ReadyAsync(run, leader.Session);
            if (!solo) await f.ReadyAsync(run, partner.Session);
            Assert.Equal(result.Entry.Visits.Count, Assert.Single(f.Raids.CombatSnapshot(leader.Session)!.Sorties).Participants.Count);
            Assert.Equal(bonus, f.Raids.CanRevive(run, leader.Session.CharacterId));
            Assert.Null(f.Raids.Selection(leader.Session, target, pending));
        });

    [Fact]
    public Task Hatchery_exit_rejects_wrong_corner_missing_selection_and_expiry() =>
        TestGameplay.RunAsync(async () =>
        {
            var f = new Fixture(19103);
            var leader = f.Admit(1);
            var partner = f.Admit(2);
            var (_, energy) = await f.EnterReadySortieAsync(leader, partner, 218);
            Assert.Null(f.Raids.CaptureHatcheryExit(partner.Session));
            var pending = Assert.IsType<DungeonEntryIntent>(f.Raids.CaptureHatcheryExit(leader.Session));
            await f.EndAsync(energy);
            Assert.Null(f.Raids.Selection(leader.Session, 222, pending));
            Assert.Null(f.Raids.Selection(leader.Session, 221));
            var intent = Assert.IsType<DungeonEntryIntent>(f.Raids.Selection(leader.Session, 221, pending));
            await using var enter = f.Transactions.Begin();
            async Task Refused(DungeonEntryIntent selection, int target = 221)
            {
                var context = new DungeonEntryContext(target, new DungeonEntryFacts(DungeonDifficulty.Normal, [], [], selection),
                    RequestMode: 0, PracticeMode: 0, energy.Participants) { IsRaidChannel = true };
                Assert.Equal(DungeonEntryFailure.MissingPrerequisite, (await f.Raids.EnterAsync(context, default)).Failure);
            }
            await Refused(pending);
            await Refused(intent, 222);
            await Refused(intent with { HatcheryExit = intent.HatcheryExit! with { Members = [leader.Session] } });
            f.Clock.Now = f.Clock.Now.AddSeconds(21);
            Assert.Null(f.Raids.Selection(leader.Session, 221, pending));
            await Refused(intent);
        });

    [Fact]
    public Task Energy_room_without_portal_grants_no_hatchery_exit() =>
        TestGameplay.RunAsync(async () =>
        {
            var f = new Fixture(19123);
            var leader = f.Admit(1);
            await f.EnterReadySortieAsync(leader, f.Admit(2), 218);
            Assert.Null(f.Raids.CaptureHatcheryExit(leader.Session));
        });

    private sealed class Fixture
    {
        private readonly SelectedSessionDomainService sessions;
        private readonly OnlineStateRegistry registry;
        private readonly OnlineCharacterRuntimeDomainService runtime;
        private readonly IDungeonRunDomainService runs;

        public Fixture(int room = 9001)
        {
            sessions = TestSessions.Directory(out registry);
            var locations = new OnlineCharacterLocationDomainService();
            runtime = new OnlineCharacterRuntimeDomainService(Clock, locations);
            Parties = TestParties.Create();
            runs = TestParties.Runs(Transactions, Parties, clock: Clock, deadlines: new NoOpWake(), activities: Activities);
            var item = new ItemReference(new object(), default, 0, 1, new ItemSnapshot { ItemId = 10096296, Count = 1 });
            var container = TestRequired.Absent<IBusinessItemContainer>((method, _) => method.Name == "GetAllAsync"
                ? ValueTask.FromResult<IReadOnlyList<ItemReference>>([item]) : null);
            var store = TestRequired.Absent<IBusinessInventoryStore>((method, args) =>
                method.Name == "FindContainer" && Equals(args![0], BusinessInventorySpace.Material) ? container : null);
            var inventory = TestRequired.Absent<ICharacterBusinessInventoryDomainService>((method, _) =>
                method.Name == "GetStore" ? store : null);
            var materialRules = TestRequired.Absent<IMaterialConsumptionRuleService>((method, _) =>
                method.Name == "IsConsumable" ? true : null);
            Settlements = new AntonRaidRewardSettlementDomainService(new AntonRaidRewardRuleService(new TestRewardContent()), new NoOpWake());
            var admission = TestRequired.Absent<IDungeonAdmissionDomainService>(
                (method, args) => method.Name == nameof(IDungeonAdmissionDomainService.ExecuteAsync)
                    ? ((Func<IDungeonAdmissionReceipt, CancellationToken, ValueTask<DungeonEntryAttempt>>)args![2]!)(
                        new EmptyReceipt(), (CancellationToken)args[3]!)
                    : null);
            var structures = TestRequired.Absent<IDungeonStructureRuleService>((method, args) =>
            {
                if (method.Name != nameof(IDungeonStructureRuleService.ResolveAsync))
                    return null;
                var dungeonId = (int)args![0]!;
                var boss = new MazeCell(0, 0);
                var layout = new DungeonLayout(
                    dungeonId, 0, 1, 1, boss, boss, room, 1,
                    new Dictionary<MazeCell, DungeonCellDefinition> { [boss] = DungeonCellDefinition.Fixed(room) },
                    BasisLevel: 85, ConsumesFatigue: false);
                return ValueTask.FromResult<DungeonLayout?>(layout);
            });
            var visit = TestRequired.Absent<IDungeonVisitDomainService>((method, args) =>
            {
                if (method.Name != nameof(IDungeonVisitDomainService.EnterGrantedPartyAsync))
                    return null;
                var participants = (IReadOnlyList<DungeonRunParticipant>)args![0]!;
                var layout = (DungeonLayout)args[1]!;
                var facts = (DungeonEntryFacts)args[2]!;
                var seed = DungeonCellSeed.CompleteEmpty(layout.StartCell, layout.StartRoomMapId);
                var change = runs.PreparePartyEntry(participants, layout, facts.Difficulty, seed, DungeonRunId.New(), Clock.GetUtcNow());
                var visits = participants.ToDictionary(
                    member => member.CharacterId,
                    _ => new DungeonRoomVisit(change.Run, true, [], [], 1));
                return ValueTask.FromResult(DungeonEntryAttempt.Accepted(new DungeonPartyEntry(layout, visits, change)));
            });
            Raids = new AntonRaidDomainService(
                sessions, locations, locations, Parties, ChannelEntryOptions.Legacy, Clock,
                Parties, new AntonRaidRuleService(new TestContent(), new Dfo.Server.Application.Parties.PartyModeRuleService()),
                new FreeMaterials(), inventory, materialRules, new NoOpWake(), Transactions,
                TestRequired.Absent<IChannelEntryDomainService>(),
                admission, visit, structures,
                runs, EventSink, Activities, Settlements);
        }

        public TestClock Clock { get; } = new();
        public DomainTransactionScope Transactions { get; } = TestRequired.TransactionScope();
        public CharacterActivityStore Activities => activities ??= new(Transactions, sessions);
        private CharacterActivityStore? activities;
        public Dfo.Server.Application.Parties.PartyService Parties { get; }
        public AntonRaidDomainService Raids { get; }
        public AntonRaidRewardSettlementDomainService Settlements { get; }
        public RecordingEventService EventSink { get; } = new();
        public IReadOnlyList<IDomainEvent> Events => EventSink.Events;

        public AntonRaidMember Admit(int id, int channel = 200)
        {
            var session = sessions.InWorld(registry, new AccountId(id), new CharacterId(id), $"raid-clear-{id}", 10000 + channel);
            runtime.Begin(session, new TownAreaKey(channel, 19, 2), new CharacterPositionState(19, 2, 10, 20, 0), true, 100);
            return new(session, new byte[] { (byte)id }, 0, 0, 0);
        }

        public async Task EndAsync(DungeonRunState run)
        {
            await using var exit = Transactions.Begin();
            Assert.Equal(run.Participants.Count, (await runs.EndRunAsync(run.RunId)).Count);
            await exit.CommitAsync(default);
        }

        public async Task<(uint RaidNumber, DungeonRunState Run)> EnterReadySortieAsync(AntonRaidMember leader, AntonRaidMember partner,
            int dungeon = TestDungeonId, bool solo = false)
        {
            var created = Raids.Create(leader, "clear-test"u8.ToArray());
            Assert.True(created.Succeeded);
            Assert.NotNull(Raids.Request(partner, leader));
            Assert.True(Raids.Respond(leader.Session, partner.Session, true).Succeeded);
            Assert.True(Raids.Assign(leader.Session, leader.Session.WireUserId, 1).Succeeded);
            Assert.True(Raids.Assign(leader.Session, partner.Session.WireUserId, solo ? (byte)2 : (byte)1).Succeeded);

            await using (var start = Transactions.Begin())
            {
                Assert.True((await Raids.StartAsync(leader.Session, default)).Started);
                await start.CommitAsync(default);
            }
            var deadline = Assert.Single(Raids.PreparationDeadlines());
            Assert.True(Raids.PrepareSquad(leader.Session, AntonRaidSquadSignal.Settings).Succeeded);
            if (solo) Assert.True(Raids.PrepareSquad(partner.Session, AntonRaidSquadSignal.Settings).Succeeded);
            Clock.Now = deadline.At;
            await using (var finish = Transactions.Begin())
            {
                Assert.NotNull((await Raids.FinishPreparationAsync(deadline, default)).AttackDeadline);
                await finish.CommitAsync(default);
            }

            var intent = Assert.IsType<DungeonEntryIntent>(Raids.Selection(leader.Session, dungeon));
            var party = Assert.IsType<PartyMembershipSnapshot>(Parties.FindByKey(Parties.KeyOf(leader.Session.CharacterId)));
            var accountsByCharacter = new Dictionary<CharacterId, AccountId>
            {
                [leader.Session.CharacterId] = leader.Session.AccountId,
                [partner.Session.CharacterId] = partner.Session.AccountId,
            };
            var participants = party.Members.OrderBy(member => member.Slot)
                .Select(member => new DungeonRunParticipant(
                    accountsByCharacter[member.CharacterId], member.CharacterId, member.Slot, member.CharacterId == party.LeaderCharacterId))
                .ToArray();
            var context = new DungeonEntryContext(dungeon, new DungeonEntryFacts(DungeonDifficulty.Normal, [], [], intent),
                RequestMode: 0, PracticeMode: 0, participants)
            { IsRaidChannel = true };

            DungeonRunState run;
            await using (var enter = Transactions.Begin())
            {
                var attempt = await Raids.EnterAsync(context, default);
                Assert.NotNull(attempt.Entry);
                run = attempt.Entry!.Visits[leader.Session.CharacterId].Run;
                await enter.CommitAsync(default);
            }

            run = await ReadyAsync(run, leader.Session);
            if (!solo) run = await ReadyAsync(run, partner.Session);
            return (created.Number, run);
        }

        public async Task<DungeonRunState> ReadyAsync(DungeonRunState run, SelectedSessionIdentity member)
        {
            await using var ready = Transactions.Begin();
            var marked = Assert.IsType<DungeonEntryChange>(runs.TryMarkParticipantReady(member.CharacterId, run.RunId, run.RoomVersion)).Run;
            await Raids.RegisterReadyAsync(member, marked, default);
            await ready.CommitAsync(default);
            return marked;
        }
    }

    private sealed class TestContent : IAntonRaidContentSource
    {
        public AntonRaidRules Load() => new(2, 20, TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5),
            10096296, 1, 10099897, 1, [TimeSpan.FromMinutes(40), TimeSpan.FromMinutes(40)])
        {
            Hatcheries = [221, 222, 223, 224],
            Buffs = [new(0, true, 30, 10, 1)],
            Phases =
            [
                new([new(TestDungeonId, AntonRaidMapStatus.Open, TestHitSymbol, 1, 5, 4, DungeonDifficulty.Normal),
                     new(218, AntonRaidMapStatus.Open, 11, 1, 5, 4, DungeonDifficulty.Normal),
                     .. Enumerable.Range(221, 4).Select(id => new AntonRaidMapRule(id, AntonRaidMapStatus.Open,
                         (uint)id, 1, 5, 1, DungeonDifficulty.Normal))],
                    [new([new(AntonRaidConditionKind.MapStatus, TestDungeonId, (uint)AntonRaidMapStatus.Cleared)],
                        [new(AntonRaidActionKind.ClearPhase)])]),
                new([new(219, AntonRaidMapStatus.Open, 20, 1, 5, 4, DungeonDifficulty.Normal)],
                    [new([new(AntonRaidConditionKind.MapStatus, 219, (uint)AntonRaidMapStatus.Cleared)],
                        [new(AntonRaidActionKind.ClearPhase)])]),
            ],
        };
    }

    private sealed class TestRewardContent : IAntonRaidRewardContentSource
    {
        public AntonRaidRewardDefinition Read()
        {
            var phase = new AntonRaidPhaseRewardDefinition(
                [new(0, 1, 0), new(2, 5, 1), new(6, 9, 2), new(10, 14, 3)],
                [new(AntonRaidRewardKind.Gold, 3, 1, 0, [new(1, new(0, 160000))]),
                 new(AntonRaidRewardKind.PartyCard, -1, 1, 0, [new(1, new(10093974, 3))]),
                 new(AntonRaidRewardKind.SquadItem, -1, 1, 1, [new(1, new(10095702, 1))])]);
            return new([phase, phase], new(10099897, 1));
        }
    }

    private sealed class FreeMaterials : IDungeonEntryMaterialsDomainService, IDungeonEntryMaterialPlan
    {
        public ValueTask<DungeonEntryMaterialPreparation> PrepareAsync(IReadOnlyList<DungeonRunParticipant> participants,
            IReadOnlyList<DungeonRequiredItem> requirements, CancellationToken ct) =>
            ValueTask.FromResult(new DungeonEntryMaterialPreparation(this));

        public ValueTask<IReadOnlyList<DungeonEntryInventoryChange>> ConsumeAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<DungeonEntryInventoryChange>>([]);
    }

    private sealed class EmptyReceipt : IDungeonAdmissionReceipt
    {
        public ImmutableArray<IDungeonAdmissionPermit> Permits => [];
        public IReadOnlyList<DungeonEntryInventoryChange> InventoryChanges => [];
    }

    private sealed class NoOpWake : IDungeonDeadlineWake
    {
        public void Wake(DungeonDeadlineKind kind) { }
    }

    private sealed class RecordingEventService : IEventService
    {
        public List<IDomainEvent> Events { get; } = [];

        public ValueTask<Guid> EnqueueAsync<T>(T payload, CancellationToken cancellationToken = default) where T : class, IDomainEvent
        {
            Events.Add(payload);
            return ValueTask.FromResult(Guid.NewGuid());
        }

        public ValueTask DirectAsync<T>(T payload, CancellationToken cancellationToken = default) where T : class, IDomainEvent
        {
            Events.Add(payload);
            return ValueTask.CompletedTask;
        }

        public ValueTask<NotificationDelivery> ProjectAsync<T>(NotificationAudience audience, T notification, CancellationToken ct)
            where T : class, INotification<T> =>
            ValueTask.FromResult(new NotificationDelivery([]));
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 19, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
