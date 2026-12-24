using System.Buffers.Binary;
using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Activities;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Quests;
using Dfo.Server.Application.Tests.Characters;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.World;

/// <summary>
/// Forgotten Land (DGN 4000) interrupt recovery, death/revive/expiry boundaries, manual exit and
/// disconnect retention, 06:00 cross-day quota reset, and the 13 active PVF quests (Issue #19).
/// </summary>
public sealed class LostLandBoundaryAndRecoveryTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Dead_before_expiry_does_not_abort_summary_or_consume_revive_coin_after_expiry()
    {
        using var fixture = Fixture();
        await fixture.Seed(1, 1, 5, 0);
        var run = TestGameplay.Run(fixture.Services, () => Begin(fixture));
        var runs = fixture.Services.DungeonRuns();

        // Die 5 seconds before exploration expiry -> wipe deadline is armed at t+65s.
        fixture.Clock.Advance(TimeSpan.FromSeconds(55));
        TestGameplay.Run(fixture.Services, () =>
        {
            Assert.NotNull(runs.TryMarkParticipantDead(fixture.Session.CharacterId, run.RunId, run.RoomVersion));
            Assert.Empty(runs.FindExpiredPartyWipes(fixture.Clock.GetUtcNow()));
        });

        // Exploration expires at t+60s: party wipe must NOT kill the run while native summary is active.
        fixture.Clock.Advance(TimeSpan.FromSeconds(5));
        var due = Assert.Single(await CaptureCompletions(fixture));
        Assert.True(await CompleteLostLand(fixture, due));
        Assert.Single(ClearMessages(fixture));

        // Post-expiry revival must be refused and leave Revive Coins untouched.
        var revival = await ReviveAsync(fixture, run.RunId);
        Assert.False(revival.Succeeded);
        Assert.Equal(5, await Coins(fixture));

        // Even past the old 10s wipe window (t+66s), FindExpiredPartyWipes must NOT abort the ending run.
        fixture.Clock.Advance(TimeSpan.FromSeconds(6));
        TestGameplay.Run(fixture.Services, () =>
        {
            Assert.Empty(runs.FindExpiredPartyWipes(fixture.Clock.GetUtcNow()));
            Assert.Equal(run.RunId, runs.Find(fixture.Session.CharacterId)!.RunId);
        });

        // Native 0x002A finishes the run cleanly without failure weakness.
        await EffectRequestTransport.SendRaw(fixture, new GameMessageMetadata(1, 0x002A, 0, 31), []);
        TestGameplay.Run(fixture.Services, () => Assert.Null(runs.Find(fixture.Session.CharacterId)));
        Assert.Equal((byte)100, fixture.Services.GetRequiredService<IWeaknessDomainService>()
            .For(fixture.Session.CharacterId).Value);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Death_and_revive_before_expiry_consumes_one_coin_and_keeps_exploration_deadline_unchanged()
    {
        using var fixture = Fixture();
        await fixture.Seed(1, 1, 5, 0);
        var run = TestGameplay.Run(fixture.Services, () => Begin(fixture));
        var runs = fixture.Services.DungeonRuns();
        var originalEndsAt = TestGameplay.Run(fixture.Services, () =>
            runs.Find(fixture.Session.CharacterId)!.LostLandExploration()!.EndsAt);

        fixture.Clock.Advance(TimeSpan.FromSeconds(10));
        TestGameplay.Run(fixture.Services, () =>
        {
            Assert.NotNull(runs.TryMarkParticipantDead(fixture.Session.CharacterId, run.RunId, run.RoomVersion));
            Assert.Empty(runs.FindExpiredPartyWipes(fixture.Clock.GetUtcNow()));
        });

        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        var revived = await ReviveAsync(fixture, run.RunId);
        Assert.True(revived.Succeeded);
        Assert.Equal(4, await Coins(fixture));

        TestGameplay.Run(fixture.Services, () =>
        {
            var current = runs.Find(fixture.Session.CharacterId)!;
            Assert.DoesNotContain(fixture.Session.CharacterId, current.DeadParticipants);
            Assert.Equal(originalEndsAt, current.LostLandExploration()!.EndsAt);
            Assert.Empty(runs.FindExpiredPartyWipes(fixture.Clock.GetUtcNow().AddSeconds(15)));
        });

        // Late death packet after expiry is ignored.
        fixture.Clock.Advance(TimeSpan.FromSeconds(48));
        TestGameplay.Run(fixture.Services, () =>
            Assert.Null(runs.TryMarkParticipantDead(fixture.Session.CharacterId, run.RunId, run.RoomVersion)));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Unrevived_death_wipe_timeout_ends_lost_land_without_weakness_and_retains_committed_items()
    {
        using var fixture = Fixture();
        var run = TestGameplay.Run(fixture.Services, () => BeginWithDrop(fixture, itemId: 10092844, count: 4));
        var runs = fixture.Services.DungeonRuns();

        await PickupAsync(fixture, groundNumber: 1, sequence: 11);
        Assert.Equal(4, fixture.Count(10092844));

        fixture.Clock.Advance(TimeSpan.FromSeconds(10));
        TestGameplay.Run(fixture.Services, () =>
        {
            Assert.NotNull(runs.TryMarkParticipantDead(fixture.Session.CharacterId, run.RunId, run.RoomVersion));
            Assert.Empty(runs.FindExpiredPartyWipes(fixture.Clock.GetUtcNow()));
        });

        fixture.Clock.Advance(TimeSpan.FromSeconds(11));
        await TestGameplay.RunAsync(fixture.Services, async () =>
        {
            var expired = Assert.Single(runs.FindExpiredPartyWipes(fixture.Clock.GetUtcNow()));
            Assert.Equal(run.RunId, expired);
            var ended = await runs.TryEndPartyWipeAsync(expired, fixture.Clock.GetUtcNow());
            Assert.NotNull(ended);
            Assert.Null(runs.Find(fixture.Session.CharacterId));
        });

        Assert.Equal((byte)100, fixture.Services.GetRequiredService<IWeaknessDomainService>()
            .For(fixture.Session.CharacterId).Value);
        TestGameplay.Run(fixture.Services, () =>
            fixture.Services.GetRequiredService<ICharacterContainerDomainService>().Clear(fixture.Session.CharacterId));
        fixture.Select(1);
        Assert.Equal(4, fixture.Count(10092844));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Manual_exit_and_disconnect_departure_keep_committed_items_clear_admission_and_apply_no_weakness()
    {
        using var fixture = Fixture();
        var runs = fixture.Services.DungeonRuns();
        var activityReading = fixture.Services.GetRequiredService<CharacterActivityReading>();

        // E1: Manual exit via 0x002A before expiry.
        var run1 = TestGameplay.Run(fixture.Services, () => BeginWithDrop(fixture, itemId: 10092844, count: 3));
        Assert.NotNull(activityReading.ConflictOfCharacter(ActivityAdmission.RunKindEntry, fixture.Session.CharacterId));
        await PickupAsync(fixture, groundNumber: 1, sequence: 15);
        Assert.Equal(3, fixture.Count(10092844));

        await EffectRequestTransport.SendRaw(fixture, new GameMessageMetadata(1, 0x002A, 0, 16), []);
        TestGameplay.Run(fixture.Services, () =>
        {
            Assert.Null(runs.Find(fixture.Session.CharacterId));
            Assert.Null(activityReading.ConflictOfCharacter(ActivityAdmission.RunKindEntry, fixture.Session.CharacterId));
        });
        Assert.Equal((byte)100, fixture.Services.GetRequiredService<IWeaknessDomainService>()
            .For(fixture.Session.CharacterId).Value);

        // E3: Disconnect departure releases run and admission while preserving committed items across relogin.
        var run2 = TestGameplay.Run(fixture.Services, () => BeginWithDrop(fixture, itemId: 10092845, count: 5));
        Assert.NotEqual(run1.RunId, run2.RunId);
        await PickupAsync(fixture, groundNumber: 1, sequence: 17);
        Assert.Equal(5, fixture.Count(10092845));

        await TestGameplay.RunAsync(fixture.Services, async () =>
        {
            Assert.True(await runs.EndAsync(fixture.Session.CharacterId, run2.RunId));
            Assert.Null(runs.Find(fixture.Session.CharacterId));
            Assert.Null(activityReading.ConflictOfCharacter(ActivityAdmission.RunKindEntry, fixture.Session.CharacterId));
            fixture.Services.GetRequiredService<ICharacterContainerDomainService>().Clear(fixture.Session.CharacterId);
        });
        Assert.Equal((byte)100, fixture.Services.GetRequiredService<IWeaknessDomainService>()
            .For(fixture.Session.CharacterId).Value);

        fixture.Select(1);
        Assert.Equal(3, fixture.Count(10092844));
        Assert.Equal(5, fixture.Count(10092845));
    }

    [SkippableFact]
    public async Task Six_am_cross_day_boundary_resets_fatigue_used_and_bonus_together_in_one_step()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        var beforeReset = new DateTimeOffset(2026, 12, 24, 5, 59, 59, TimeSpan.FromHours(8));
        var atReset = new DateTimeOffset(2026, 12, 24, 6, 0, 0, TimeSpan.FromHours(8));
        var clock = new ManualClock(beforeReset);
        await using var fixture = new LearningFixture(useArchive: true, configure: services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton(new Dfo.Server.Infrastructure.Content.PvfContentOptions { ArchivePath = ContentArchive.Path });
            new Dfo.Server.Protocol.ProtocolModule().ConfigureServices(services,
                new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        });
        await fixture.SeedAsync();
        await TestGameplay.RunAsync(fixture.Services, async () =>
        {
            await using var tx = fixture.Scope.Begin();
            await fixture.Services.GetRequiredService<ICharacterDomainService>().Get(new(71)).SetLevelAsync(70, default);
            await tx.CommitAsync(default);
        });

        var domain = fixture.Services.GetRequiredService<ILostLandDungeonDomainService>();
        var fatigue = fixture.Services.GetRequiredService<ICharacterFatigueDomainService>();
        var events = fixture.Services.GetRequiredService<Dfo.Server.Abstractions.DomainEvents.IEventService>();
        var beforePeriod = (await domain.ReadQuotaAtAsync(new(71), beforeReset, default)).Period;

        await TestGameplay.RunAsync(fixture.Services, async () =>
        {
            await using var tx = fixture.Scope.Begin();
            await fatigue.SpendAsync(new(71), 100, default);
            await events.DirectAsync(new LostLandEntryRecorded(new(71), beforePeriod, null, 2));
            await events.DirectAsync(new LostLandTicketUsed(new(71), beforePeriod, null));
            await tx.CommitAsync(default);
        });

        var pre = await domain.ReadQuotaAtAsync(new(71), beforeReset, default);
        Assert.Equal(3, pre.Maximum);
        Assert.Equal(2, pre.Used);
        Assert.Equal(1, pre.Remaining);
        Assert.Equal(100, pre.ConsumedFatigue);

        var post = await domain.ReadQuotaAtAsync(new(71), atReset, default);
        Assert.Equal(beforePeriod.AddDays(1), post.Period);
        Assert.Equal(1, post.Maximum);
        Assert.Equal(0, post.Used);
        Assert.Equal(1, post.Remaining);
        Assert.Equal(0, post.ConsumedFatigue);
    }

    [SkippableFact]
    public async Task All_thirteen_active_lost_land_quests_load_and_13602_passive_object_report_requires_dgn_4000()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        await using var fixture = new LearningFixture(useArchive: true, configure: services =>
            services.AddSingleton(new Dfo.Server.Infrastructure.Content.PvfContentOptions { ArchivePath = ContentArchive.Path }));
        await fixture.SeedAsync();

        var questSource = fixture.Services.GetRequiredService<IQuestDefinitionSource>();
        for (var questId = 13601; questId <= 13613; questId++)
        {
            var quest = await questSource.GetAsync(questId, default);
            Assert.NotNull(quest);
            Assert.Equal(QuestGrade.Side, quest!.Grade);
        }

        // Quest 13602 targets passive object 37080 inside DGN 4000: accepted in DGN 4000, refused outside.
        var quest13602 = (await questSource.GetAsync(13602, default))!;
        Assert.Contains(quest13602.KillObjectives.Targets, obj =>
            obj.Scope == new QuestKillScope(QuestKillScopeKind.Dungeon, 4000)
            && obj.Target == new QuestKillTarget(QuestKillTargetKind.Exact, 37080, HuntEnemyTargetTypes.PassiveObject));

        await TestGameplay.RunAsync(fixture.Services, async () =>
        {
            var logs = fixture.Services.GetRequiredService<ICharacterQuestLogDomainService>();
            var log = logs.LogOf(new(1), new(71));
            var runs = TestParties.Runs(fixture.Scope);
            var structures = fixture.Services.GetRequiredService<IDungeonStructureRuleService>();
            var triggers = new QuestTriggerDomainService(
                logs, runs, structures,
                TestRequired.Absent<IDailyChallengeDomainService>(),
                TestRequired.DisabledQuestRules());

            await using (var tx = fixture.Scope.Begin())
            {
                var accepted = await log.AcceptAsync(quest13602, default);
                Assert.True(accepted.Accepted);
                await tx.CommitAsync(default);
            }

            // Outside DGN 4000 -> refused.
            await using (var tx = fixture.Scope.Begin())
            {
                var refused = await triggers.ApplyClientReportAsync(
                    new(1), new(71), quest13602, selector: 0x10, increment: false, isFresh: true, default);
                Assert.Equal(QuestAdvanceVerdict.Refused, refused.Verdict);
                await tx.CommitAsync(default);
            }

            // Inside DGN 4000 -> accepted and trigger value decrements to 0.
            var layout = await fixture.Services.GetRequiredService<ILostLandRuleService>()
                .LayoutAsync(DungeonEntryFacts.None, 17, default);
            runs.PreparePartyEntry([new(new(1), new(71), 0, true)], layout, 0,
                DungeonCellSeed.CompleteEmpty(layout.StartCell, layout.StartRoomMapId),
                DungeonRunId.New(), DateTimeOffset.UnixEpoch);

            await using (var tx = fixture.Scope.Begin())
            {
                var accepted = await triggers.ApplyClientReportAsync(
                    new(1), new(71), quest13602, selector: 0x10, increment: false, isFresh: true, default);
                Assert.Equal(QuestAdvanceVerdict.Advanced, accepted.Verdict);
                await tx.CommitAsync(default);
            }

            var carried = await log.CarriedAsync(default);
            var active = Assert.Single(carried, q => q.QuestId == 13602);
            Assert.Equal(0, active.TriggerValue);
        });
    }

    private static async Task<DungeonRevivalResult> ReviveAsync(ShopFixture fixture, DungeonRunId runId) =>
        await TestGameplay.RunAsync(fixture.Services, async () =>
        {
            var scope = (Dfo.Server.Application.Transactions.DomainTransactionScope)
                fixture.Services.GetRequiredService<Dfo.Server.Abstractions.Transactions.IDomainTransactionAccessor>();
            await using var tx = scope.Begin();
            var result = await fixture.Services.GetRequiredService<IDungeonRevivalDomainService>()
                .ReviveAsync(fixture.Session, fixture.Session.CharacterId, runId, default);
            if (result.Succeeded) await tx.CommitAsync(default);
            return result;
        });

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => this.now;
    }

    private static async Task<int> Coins(ShopFixture shop) =>
        (await shop.Services.GetRequiredService<ICharacterContainerDomainService>()
            .FindContainer(shop.Session.CharacterId, InventoryContainerType.Main)!
            .GetAsync(1, default))?.Snapshot.ToCore().Value ?? 0;

    private static async Task PickupAsync(ShopFixture fixture, ushort groundNumber, ushort sequence)
    {
        var body = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(body, groundNumber);
        await EffectRequestTransport.SendRaw(fixture, new GameMessageMetadata(1, 0x002B, 0, sequence), body);
    }

    private static IGameNotiMessage[] ClearMessages(ShopFixture fixture) => fixture.Sender.Messages
        .OfType<IGameNotiMessage>().Where(message => message.MessageType == ServerMessageType.GameEnableClearDungeon).ToArray();
    private static InternalCommandOrigin Origin() => new(GameplayCallSource.Timer,
        GameplayCallChain.NewRoot(GameplayCallSource.Timer), "timer:lost-land-boundary-test");
    private static async ValueTask<IReadOnlyList<LostLandCompletion>> CaptureCompletions(ShopFixture fixture) => (await fixture.Services
        .GetRequiredService<ICommandBus>().SendInternalAsync(new CaptureLostLandCompletionsCommand(), Origin())).Due;
    private static ValueTask<bool> CompleteLostLand(ShopFixture fixture, LostLandCompletion completion) => fixture.Services
        .GetRequiredService<ICommandBus>().SendInternalAsync(new CompleteLostLandCommand(completion), Origin());

    private static ShopFixture Fixture()
    {
        var fixture = new ShopFixture(services =>
        {
            services.AddSingleton<QuestTestCommands.PublishedView>();
            services.AddSingleton<ISelectedCharacterCurrentViewDomainService, ExitView>();
            services.AddDungeonRunsAs(provider => TestParties.Runs(
                provider.GetRequiredService<Dfo.Server.Abstractions.Transactions.IDomainTransactionAccessor>(),
                parties: provider.GetRequiredService<Dfo.Server.Abstractions.Parties.IPartyService>(),
                weakness: provider.GetRequiredService<IWeaknessDomainService>(),
                participation: provider.GetRequiredService<IDungeonParticipationDomainService>(),
                clock: provider.GetRequiredService<TimeProvider>(),
                activities: provider.GetRequiredService<CharacterActivityStore>()));
        });
        fixture.Sql("INSERT INTO character_condition(character_id,pc_room_state) VALUES(1,0); INSERT INTO character_settings(character_id) VALUES(1); INSERT INTO character_pvp_record(character_id) VALUES(1); INSERT INTO character_pvp_skill_state(character_id) VALUES(1); INSERT INTO character_expert_job(character_id) VALUES(1);");
        return fixture;
    }

    private sealed class ExitView(QuestTestCommands.PublishedView inner) : ISelectedCharacterCurrentViewDomainService
    {
        public async ValueTask<SelectCharacterResult?> TryLoadAsync(SelectedSessionIdentity session, CancellationToken token)
        {
            var result = (await inner.TryLoadAsync(session, token))!;
            return result with
            {
                World = result.World with
                {
                    Channel = result.World.Channel with { Spawn = new(0, 0, 0, 0, 0, 0, false) }
                }
            };
        }
    }

    private static DungeonRunState Begin(ShopFixture fixture) =>
        BeginSeed(fixture, new DungeonCellSeed(new(0, 0), 61000, 1,
            [new DungeonCellActorState(1, new(3001, 1, 0) { IsHostile = true }, false, false, [], IsMonster: true)], []));

    private static DungeonRunState BeginWithDrop(ShopFixture fixture, int itemId, int count) =>
        BeginSeed(fixture, new DungeonCellSeed(new(0, 0), 61000, 1, [],
            [new DungeonGroundItem(1, itemId, count, 0, IsEquipment: false, DungeonGroundItemSource.FromActor(1))]));

    private static DungeonRunState BeginSeed(ShopFixture fixture, DungeonCellSeed seed)
    {
        var layout = new DungeonLayout(4000, 0, 2, 1, new(0, 0), new(1, 0), 61000, 17,
            new Dictionary<MazeCell, DungeonCellDefinition>
            {
                [new(0, 0)] = DungeonCellDefinition.Fixed(61000),
                [new(1, 0)] = DungeonCellDefinition.Fixed(61001),
            })
        {
            Mode = new DungeonRunMode.LostLand(new(60, 1200, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2), [], [])),
            ConsumesFatigue = false,
            NoGiveupPenalty = true,
        };
        var runs = fixture.Services.DungeonRuns();
        var run = fixture.InTransaction(() => runs.PreparePartyEntry(
            [new(fixture.Session.AccountId, fixture.Session.CharacterId, 0, true)],
            layout, 0, seed, DungeonRunId.New(), fixture.Clock.GetUtcNow()).Run);
        fixture.Services.GetRequiredService<Dfo.Server.Protocol.Game.Dungeons.DungeonRunDeliveryRegistry>()
            .Register(run.RunId, [fixture.Session]);
        runs.TryMarkParticipantReady(fixture.Session.CharacterId, run.RunId, run.RoomVersion);
        return run;
    }
}
