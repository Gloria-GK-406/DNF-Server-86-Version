using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Quests;
using Dfo.Server.Application.World;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Microsoft.Extensions.DependencyInjection;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Quests;

public sealed class QuestTriggerDomainServiceTests
{
    private static readonly AccountId Account = new(6);
    private static readonly CharacterId Character = new(60);

    [Theory]
    [InlineData(87, 15262, DungeonQuestConnectionState.Active, -1, 0x10, true)]
    [InlineData(87, 15263, DungeonQuestConnectionState.Active, -1, 0x10, false)]
    [InlineData(88, 15262, DungeonQuestConnectionState.Active, -1, 0x10, false)]
    [InlineData(87, 15262, DungeonQuestConnectionState.Cleared, -1, 0x10, false)]
    [InlineData(87, 15262, DungeonQuestConnectionState.Active, 1, 0x10, false)]
    [InlineData(87, 15262, DungeonQuestConnectionState.Active, -1, 0x20, false)]
    [InlineData(0, 15262, DungeonQuestConnectionState.Active, -1, 0x10, false)]
    public async Task CyclePassiveObjectReportPersistsOnlyForItsBoundActiveQuest(
        int dungeonId, int boundQuestId, DungeonQuestConnectionState state,
        int requiredDifficulty, byte selector, bool accepted)
    {
        await TestGameplay.RunAsync(async () =>
        {
            using var fixture = new ShopFixture();
            fixture.Sql("INSERT INTO character_active_quests VALUES(1,0,15262,1)");
            var runs = TestParties.Runs();
            if (dungeonId > 0)
                runs.Begin(fixture.Session.CharacterId,
                    Layout(new(DungeonRunPurposeKind.Cycle, boundQuestId, state)) with { DungeonId = dungeonId },
                    difficulty: (Dfo.Server.Data.World.DungeonDifficulty)2);
            var quest = Quest1776() with
            {
                QuestId = 15262,
                Grade = QuestGrade.Circle,
                KillObjectives = QuestKillObjectiveParser.Parse("hunt enemy",
                    [87, requiredDifficulty, 10199, HuntEnemyTargetTypes.PassiveObject, 1]),
            };
            var service = new QuestTriggerDomainService(
                fixture.Services.GetRequiredService<ICharacterQuestLogDomainService>(), runs, Structures(), TestRequired.Absent<IDailyChallengeDomainService>(), TestRequired.DisabledQuestRules());
            QuestAdvance result;
            await using (var transaction = ((DomainTransactionScope)fixture.Services
                .GetRequiredService<IDomainTransactionAccessor>()).Begin())
            {
                result = await service.ApplyClientReportAsync(fixture.Session.AccountId,
                    fixture.Session.CharacterId, quest, selector, increment: false, isFresh: true, CancellationToken.None);
                await transaction.CommitAsync(CancellationToken.None);
            }

            Assert.Equal(accepted ? QuestAdvanceVerdict.Advanced : QuestAdvanceVerdict.Refused, result.Verdict);
            Assert.Equal(accepted ? 0 : 1,
                fixture.Scalar("SELECT trigger_value FROM character_active_quests WHERE quest_id=15262"));
            Assert.Equal(1, fixture.Scalar("SELECT COUNT(*) FROM character_active_quests WHERE quest_id=15262"));
        });
    }

    [Fact]
    public async Task Quest1776PassiveObjectReportIsAcceptedInItsActiveStoryRun()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var runs = TestParties.Runs();
            runs.Begin(Character, Layout(DungeonRunPurpose.QuestLinked(
                1776, DungeonQuestConnectionState.Active)), difficulty: 0);
            var logs = new RecordingLogs();
            var service = new QuestTriggerDomainService(logs, runs, Structures(), TestRequired.Absent<IDailyChallengeDomainService>(), TestRequired.DisabledQuestRules());

            var result = await service.ApplyClientReportAsync(
                Account, Character, Quest1776(), 0x10, increment: false, isFresh: true, CancellationToken.None);

            Assert.Equal(QuestAdvanceVerdict.Advanced, result.Verdict);
            Assert.Equal(1, logs.AdvanceCalls);
        });
    }

    [Fact]
    public async Task TheSameReportIsRefusedInAnOrdinaryRun()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var runs = TestParties.Runs();
            runs.Begin(Character, Layout(DungeonRunPurpose.Ordinary), difficulty: 0);
            var logs = new RecordingLogs();
            var service = new QuestTriggerDomainService(logs, runs, Structures(), TestRequired.Absent<IDailyChallengeDomainService>(), TestRequired.DisabledQuestRules());

            var result = await service.ApplyClientReportAsync(
                Account, Character, Quest1776(), 0x10, increment: false, isFresh: true, CancellationToken.None);

            Assert.Equal(QuestAdvanceVerdict.Refused, result.Verdict);
            Assert.Equal(0, logs.AdvanceCalls);
        });
    }

    [Fact]
    public async Task A_dungeon_connecting_no_maze_to_the_quest_binds_its_objects_by_standing_in_it()
    {
        // 13503 rescues 2010's residents (passive objects) in an ordinary run: 2010 connects no
        // maze to the quest, so being in 2010 is what makes the report possible.
        await TestGameplay.RunAsync(async () =>
        {
            var runs = TestParties.Runs();
            runs.Begin(Character, Layout(DungeonRunPurpose.Ordinary) with { DungeonId = 2010 }, difficulty: (Dfo.Server.Data.World.DungeonDifficulty)1);
            var logs = new RecordingLogs();
            var service = new QuestTriggerDomainService(logs, runs, Structures(), TestRequired.Absent<IDailyChallengeDomainService>(), TestRequired.DisabledQuestRules());
            var rescue = Quest1776() with
            {
                QuestId = 13503,
                KillObjectives = QuestKillObjectiveParser.Parse("hunt enemy",
                    [2010, -1, 19034, HuntEnemyTargetTypes.PassiveObject, 2, 2010, -1, 19036, HuntEnemyTargetTypes.PassiveObject, 2]),
            };

            Assert.Equal(QuestAdvanceVerdict.Advanced,
                (await service.ApplyClientReportAsync(Account, Character, rescue, 0x20, increment: false, isFresh: true, CancellationToken.None)).Verdict);
            var elsewhere = rescue with
            {
                KillObjectives = QuestKillObjectiveParser.Parse("hunt enemy", [-1, -1, 19034, HuntEnemyTargetTypes.PassiveObject, 2]),
            };
            Assert.Equal(QuestAdvanceVerdict.Refused,
                (await service.ApplyClientReportAsync(Account, Character, elsewhere, 0x10, increment: false, isFresh: true, CancellationToken.None)).Verdict);
            Assert.Equal(1, logs.AdvanceCalls);
        });
    }

    [Fact]
    public async Task Companion_clear_map_advances_only_on_verified_client_report_with_living_companion()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var clock = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
            using var fixture = new ShopFixture(s => s.AddSingleton<TimeProvider>(clock));
            var logs = fixture.Services.GetRequiredService<ICharacterQuestLogDomainService>();
            var runs = TestParties.Runs(clock: clock);
            var quest12001 = new QuestDefinition(
                12001, "新手教程 - 调查王的遗迹", QuestGrade.Achievement, null, new LevelRange(85, 99),
                null, 150, -1, [], "clear map", "G", true, false,
                null, null, null, null, null, [], [], [], [],
                InitialTrigger: 1)
            {
                ObjectiveSubType = 0,
                ObjectiveArguments = [4812, 26514],
                GiveUpRestriction = 1,
            };

            Assert.Equal(QuestObjectiveAuthority.Client, QuestObjectives.AuthorityOver(quest12001, 0));
            Assert.Equal(QuestObjectiveAuthority.None, QuestObjectives.AuthorityOver(quest12001, 0x10));

            var service = new QuestTriggerDomainService(
                logs, runs, Structures(), TestRequired.Absent<IDailyChallengeDomainService>(), TestRequired.DisabledQuestRules());

            async ValueTask<QuestAdvance> ReportAsync(byte selector = 0, bool increment = false)
            {
                await using var tx = ((DomainTransactionScope)fixture.Services
                    .GetRequiredService<IDomainTransactionAccessor>()).Begin();
                var advance = await service.ApplyClientReportAsync(
                    fixture.Session.AccountId, fixture.Session.CharacterId, quest12001,
                    selector, increment, isFresh: true, CancellationToken.None);
                await tx.CommitAsync(CancellationToken.None);
                return advance;
            }

            // Not carried -> NotCarried.
            Assert.Equal(QuestAdvanceVerdict.NotCarried, (await ReportAsync()).Verdict);

            // Accept quest 12001 at T0.
            await using (var tx = ((DomainTransactionScope)fixture.Services
                .GetRequiredService<IDomainTransactionAccessor>()).Begin())
            {
                Assert.True((await logs.LogOf(fixture.Session.AccountId, fixture.Session.CharacterId)
                    .AcceptAsync(quest12001, CancellationToken.None)).Accepted);
                await tx.CommitAsync(CancellationToken.None);
            }

            // No active run -> Refused.
            Assert.Equal(QuestAdvanceVerdict.Refused, (await ReportAsync()).Verdict);

            // Helper to start a two-room DGN 33 run (start room with allied APC 26514, boss room with hostile boss).
            DungeonLayout KingsRuinsLayout(int startMap, int bossMap, DungeonRunPurpose purpose,
                bool isPractice = false, DungeonRunMode? mode = null) =>
                new(
                    33, 1, 2, 1,
                    new MazeCell(0, 0), new MazeCell(1, 0),
                    startMap, 42,
                    new Dictionary<MazeCell, DungeonCellDefinition>
                    {
                        [new MazeCell(0, 0)] = FixedRoomWithBoss(startMap),
                        [new MazeCell(1, 0)] = FixedRoomWithBoss(bossMap),
                    },
                    Purpose: purpose)
                {
                    IsPractice = isPractice,
                    Mode = mode ?? DungeonRunMode.Ordinary,
                };

            DungeonCellSeed StartCell(int mapId) => new(
                new MazeCell(0, 0), mapId, 1,
                [
                    new DungeonCellActorState(1, new DungeonRoomActor(26514, 85, 5, 0) { IsHostile = false },
                        IsAiCharacter: true, IsDead: false, [], IsMonster: false),
                ],
                []);

            DungeonCellSeed BossCell(int mapId) => new(
                new MazeCell(1, 0), mapId, 10,
                [
                    new DungeonCellActorState(10, new DungeonRoomActor(9001, 85, 3, 0) { IsHostile = true },
                        IsAiCharacter: false, IsDead: false, [], IsMonster: true),
                ],
                []);

            void KillActor(ushort sequence)
            {
                var claim = Assert.IsType<DungeonActorDeathClaim>(runs.TryClaimActorDeath(fixture.Session.CharacterId, sequence));
                Assert.NotNull(runs.CommitActorDeathChange(claim));
            }

            // 1. Ordinary maze (boss map 4806, not 4812) -> Refused.
            clock.Advance(TimeSpan.FromSeconds(5));
            var ordinaryEntry = runs.PreparePartyEntry(
                [new DungeonRunParticipant(fixture.Session.AccountId, fixture.Session.CharacterId, 0, true)],
                KingsRuinsLayout(4801, 4806, DungeonRunPurpose.Ordinary),
                0, StartCell(4801), DungeonRunId.New(), clock.GetUtcNow());
            Assert.NotNull(runs.TryMove(fixture.Session.CharacterId, ordinaryEntry.Run.RunId, ordinaryEntry.Run.RoomVersion,
                new MazeCell(1, 0), BossCell(4806)));
            KillActor(10);
            Assert.Equal(QuestAdvanceVerdict.Refused, (await ReportAsync()).Verdict);

            // 2. Practice run on 4812 -> Refused.
            clock.Advance(TimeSpan.FromSeconds(5));
            var practiceEntry = runs.PreparePartyEntry(
                [new DungeonRunParticipant(fixture.Session.AccountId, fixture.Session.CharacterId, 0, true)],
                KingsRuinsLayout(4808, 4812, DungeonRunPurpose.QuestLinked(12001, DungeonQuestConnectionState.Active), isPractice: true),
                0, StartCell(4808), DungeonRunId.New(), clock.GetUtcNow());
            Assert.NotNull(runs.TryMove(fixture.Session.CharacterId, practiceEntry.Run.RunId, practiceEntry.Run.RoomVersion,
                new MazeCell(1, 0), BossCell(4812)));
            KillActor(10);
            Assert.Equal(QuestAdvanceVerdict.Refused, (await ReportAsync()).Verdict);

            // 3. Hell mode run on 4812 -> Refused.
            clock.Advance(TimeSpan.FromSeconds(5));
            var hellEntry = runs.PreparePartyEntry(
                [new DungeonRunParticipant(fixture.Session.AccountId, fixture.Session.CharacterId, 0, true)],
                KingsRuinsLayout(4808, 4812, DungeonRunPurpose.Ordinary,
                    mode: new DungeonRunMode.Hell(new HellEntryPlan(0, new MazeCell(0, 0), 4808, []))),
                0, StartCell(4808), DungeonRunId.New(), clock.GetUtcNow());
            Assert.NotNull(runs.TryMove(fixture.Session.CharacterId, hellEntry.Run.RunId, hellEntry.Run.RoomVersion,
                new MazeCell(1, 0), BossCell(4812)));
            KillActor(10);
            Assert.Equal(QuestAdvanceVerdict.Refused, (await ReportAsync()).Verdict);

            // 4. Companion APC 26514 dies in start room 4808 before boss 4812 is cleared -> forged 0x0021 Refused.
            clock.Advance(TimeSpan.FromSeconds(5));
            var deadApcEntry = runs.PreparePartyEntry(
                [new DungeonRunParticipant(fixture.Session.AccountId, fixture.Session.CharacterId, 0, true)],
                KingsRuinsLayout(4808, 4812, DungeonRunPurpose.QuestLinked(12001, DungeonQuestConnectionState.Active)),
                0, StartCell(4808), DungeonRunId.New(), clock.GetUtcNow());
            KillActor(1); // Allied APC 26514 dies.
            Assert.Contains(26514, runs.Find(fixture.Session.CharacterId)!.DeadAlliedApcCodes);
            Assert.NotNull(runs.TryMove(fixture.Session.CharacterId, deadApcEntry.Run.RunId, deadApcEntry.Run.RoomVersion,
                new MazeCell(1, 0), BossCell(4812)));
            KillActor(10);
            Assert.Equal(QuestAdvanceVerdict.Refused, (await ReportAsync()).Verdict);
            Assert.Equal(1, fixture.Scalar("SELECT trigger_value FROM character_active_quests WHERE quest_id=12001"));

            // 5. Real quest maze 4808 -> 4812 with companion alive: before boss dies -> Refused;
            //    after boss dies -> increment=true / selector!=0 Refused; accepted-after-clear -> Refused;
            //    valid report (selector=0, increment=false) -> Advanced 1->0; repeat -> Unchanged(0).
            clock.Advance(TimeSpan.FromSeconds(5));
            var liveEntry = runs.PreparePartyEntry(
                [new DungeonRunParticipant(fixture.Session.AccountId, fixture.Session.CharacterId, 0, true)],
                KingsRuinsLayout(4808, 4812, DungeonRunPurpose.QuestLinked(12001, DungeonQuestConnectionState.Active)),
                0, StartCell(4808), DungeonRunId.New(), clock.GetUtcNow());
            Assert.NotNull(runs.TryMove(fixture.Session.CharacterId, liveEntry.Run.RunId, liveEntry.Run.RoomVersion,
                new MazeCell(1, 0), BossCell(4812)));
            Assert.Equal(QuestAdvanceVerdict.Refused, (await ReportAsync()).Verdict);

            KillActor(10);
            Assert.True(runs.Find(fixture.Session.CharacterId)!.ClearedRoomMapTimes.ContainsKey(4812));
            Assert.Equal(QuestAdvanceVerdict.Refused, (await ReportAsync(selector: 0, increment: true)).Verdict);
            Assert.Equal(QuestAdvanceVerdict.Refused, (await ReportAsync(selector: 0x10, increment: false)).Verdict);

            // Re-accepting after clear cannot inherit the prior clear timestamp.
            clock.Advance(TimeSpan.FromSeconds(5));
            await using (var tx = ((DomainTransactionScope)fixture.Services
                .GetRequiredService<IDomainTransactionAccessor>()).Begin())
            {
                var log = logs.LogOf(fixture.Session.AccountId, fixture.Session.CharacterId);
                Assert.True(await log.GiveUpAsync(12001, CancellationToken.None));
                Assert.True((await log.AcceptAsync(quest12001, CancellationToken.None)).Accepted);
                await tx.CommitAsync(CancellationToken.None);
            }
            Assert.Equal(QuestAdvanceVerdict.Refused, (await ReportAsync()).Verdict);

            // Fresh run accepted BEFORE clear succeeds and is idempotent on repeat.
            clock.Advance(TimeSpan.FromSeconds(5));
            var validEntry = runs.PreparePartyEntry(
                [new DungeonRunParticipant(fixture.Session.AccountId, fixture.Session.CharacterId, 0, true)],
                KingsRuinsLayout(4808, 4812, DungeonRunPurpose.QuestLinked(12001, DungeonQuestConnectionState.Active)),
                0, StartCell(4808), DungeonRunId.New(), clock.GetUtcNow());
            Assert.NotNull(runs.TryMove(fixture.Session.CharacterId, validEntry.Run.RunId, validEntry.Run.RoomVersion,
                new MazeCell(1, 0), BossCell(4812)));
            KillActor(10);

            var advanced = await ReportAsync();
            Assert.Equal(QuestAdvanceVerdict.Advanced, advanced.Verdict);
            Assert.Equal(0u, advanced.Trigger.PackedValue);
            Assert.Equal(0, fixture.Scalar("SELECT trigger_value FROM character_active_quests WHERE quest_id=12001"));

            var repeated = await ReportAsync();
            Assert.Equal(QuestAdvanceVerdict.Unchanged, repeated.Verdict);
            Assert.Equal(0u, repeated.Trigger.PackedValue);
        });
    }

    private static DungeonCellDefinition FixedRoomWithBoss(int mapId) =>
        DungeonCellDefinition.Fixed(mapId) with { BossMapCandidates = [mapId] };

    /// <summary>144 connects a maze to 1776 and 87 one to the cycle quest 15262; 2010 connects none.</summary>
    private static DungeonStructureRuleService Structures() =>
        new(new ConnectedDungeons(), new NoMaps(), TestRequired.NoQuests);

    private sealed class ConnectedDungeons : IDungeonDefinitionSource
    {
        public ValueTask<DungeonDefinition?> GetAsync(int dungeonId, CancellationToken cancellationToken)
        {
            DungeonQuestConnection? connection = dungeonId switch
            {
                144 => new(DungeonQuestConnectionState.Active, 1776, -1),
                87 => new(DungeonQuestConnectionState.Active, 15262, -1),
                _ => null,
            };
            var cell = new MazeCell(0, 0);
            return ValueTask.FromResult<DungeonDefinition?>(new(dungeonId, $"dungeon/{dungeonId}.dgn", 1, true,
            [
                new MazeDefinition(0, 1, 1, new Dictionary<MazeCell, DungeonCellDefinition> { [cell] = DungeonCellDefinition.Fixed(1) },
                    [cell], [cell]),
                new MazeDefinition(1, 1, 1, new Dictionary<MazeCell, DungeonCellDefinition> { [cell] = DungeonCellDefinition.Fixed(1) },
                    [cell], [cell], connection),
            ]));
        }
    }

    private sealed class NoMaps : IDungeonMapDefinitionSource
    {
        public ValueTask<DungeonMapDefinition?> GetAsync(int mapId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<DungeonMapDefinition?>(null);
        public ValueTask<IReadOnlyList<DungeonMapDefinition>> ListForDungeonAsync(int dungeonId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<DungeonMapDefinition>>([]);
    }

    private static QuestDefinition Quest1776() =>
        new(1776, "", null, null, null, null, null, null, [], "hunt enemy", "",
            null, null, null, null, null, null, null, [], [], [], [],
            InitialTrigger: 1,
            KillObjectives: QuestKillObjectiveParser.Parse("hunt enemy", [144, -1, 13099, HuntEnemyTargetTypes.PassiveObject, 1]));

    private static DungeonLayout Layout(DungeonRunPurpose purpose) =>
        new(
            144,
            1,
            2,
            1,
            new MazeCell(0, 0),
            new MazeCell(1, 0),
            1,
            42,
            new Dictionary<MazeCell, DungeonCellDefinition> {
                [new MazeCell(0, 0)] = DungeonCellDefinition.Fixed(1),
                [new MazeCell(1, 0)] = DungeonCellDefinition.Fixed(2),
            },
            Purpose: purpose);

    private sealed class RecordingLogs : ICharacterQuestLogDomainService
    {
        public int AdvanceCalls { get; private set; }

        public IQuestLog LogOf(AccountId accountId, CharacterId characterId)
        {
            Assert.Equal(Account, accountId);
            Assert.Equal(Character, characterId);
            return new Log(this);
        }

        private sealed class Log(RecordingLogs owner) : IQuestLog
        {
            public CharacterId CharacterId => Character;

            public ValueTask<QuestAdvance> AdvanceAsync(
                QuestDefinition definition,
                byte selector,
                bool increment,
                CancellationToken cancellationToken)
            {
                owner.AdvanceCalls++;
                return ValueTask.FromResult(
                    new QuestAdvance(QuestAdvanceVerdict.Advanced, new QuestTrigger(0)));
            }

            public ValueTask<IReadOnlyList<CarriedQuest>> CarriedAsync(CancellationToken cancellationToken) =>
                throw new NotSupportedException();
            public ValueTask<CarriedQuest?> FindCarriedAsync(int questId, CancellationToken cancellationToken) =>
                throw new NotSupportedException();
            public ValueTask<IReadOnlyList<ClearedQuest>> ClearedAsync(CancellationToken cancellationToken) =>
                throw new NotSupportedException();
            public ValueTask<IReadOnlyList<int>> TrackedAsync(CancellationToken cancellationToken) =>
                throw new NotSupportedException();
            public ValueTask<QuestAcceptance> AcceptAsync(QuestDefinition definition, CancellationToken cancellationToken) =>
                throw new NotSupportedException();
            public ValueTask<bool> RecordProgressAsync(CarriedQuest asLastSeen, int triggerValue, CancellationToken cancellationToken) =>
                throw new NotSupportedException();
            public ValueTask<bool> CompleteAsync(int questId, byte mark, CancellationToken cancellationToken) =>
                throw new NotSupportedException();
            public ValueTask<IReadOnlyList<int>> CompleteWithoutRewardsAsync(
                IReadOnlyCollection<int> questIds, CancellationToken cancellationToken) =>
                throw new NotSupportedException();
            public ValueTask ForgetAsync(IReadOnlySet<int> questIds, CancellationToken ct) => throw new NotSupportedException();            public ValueTask<bool> GiveUpAsync(int questId, CancellationToken cancellationToken) =>
                throw new NotSupportedException();
            public ValueTask TrackAsync(IReadOnlyList<int> questIds, CancellationToken cancellationToken) =>
                throw new NotSupportedException();
        }
    }
}
