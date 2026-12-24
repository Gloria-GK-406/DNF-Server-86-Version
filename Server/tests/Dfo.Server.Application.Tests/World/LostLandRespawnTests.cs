using System.Buffers.Binary;
using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Tests.Characters;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Application.Tests.World;

/// <summary>
/// A21 CMD 0x0211 (<c>SUMMON_MONSTER</c>) conditional respawn authorization, zone level resolution,
/// crystal/fever integration, and atomic staging for Forgotten Land (DGN 4000, Issue #19).
/// </summary>
public sealed class LostLandRespawnTests
{
    private static readonly AccountId Account = new(1);
    private static readonly CharacterId Character = new(71);
    private static readonly MazeCell CellA = new(9, 6);
    private static readonly MazeCell CellB = new(2, 6);
    private const int MapHarbor = 1000;
    private const int MapForest = 1001;
    private const int HarborMob = 69639;
    private const int ForestNamed = 59803;
    private const int ChaserCode = 59822;

    [Fact]
    [Trait("Category", "Unit")]
    public void Respawn_policy_resolves_declarations_and_limits_partial_refills_at_the_cooldown_boundary()
    {
        static DungeonRoomActor Template(params int[] parameters) => new(HarborMob, 30, 0)
        {
            Declaration = new(HarborMob, DungeonActorSpawnSource.ConditionalSummon, 0) { Parameters = parameters },
        };
        var last = DateTimeOffset.UnixEpoch;
        var facts = new LostLandRespawnPolicy.Facts(last.AddSeconds(30), last, Living: 1,
            SummonedInRun: 2, RunLimit: 10, UsedSequences: 3, Requested: 5);
        var row = Template(1500, 4, 30);
        Assert.Equal("MapDeclaresNoSummon", LostLandRespawnPolicy.Decide([], facts).Refusal);
        foreach (var bad in new[] { Template(1500, 4), Template(1500, 0, 30), Template(1500, 4, -1) })
            Assert.Equal("InvalidSummonDeclaration", LostLandRespawnPolicy.Decide([bad], facts).Refusal);
        Assert.Equal("CooldownActive", LostLandRespawnPolicy.Decide([row], facts with { Now = facts.Now.AddTicks(-1) }).Refusal);
        Assert.Equal(new LostLandRespawnPolicy.Decision(row, 3, null), LostLandRespawnPolicy.Decide([row], facts));
        Assert.Equal(1, LostLandRespawnPolicy.Decide([row], facts with { RunLimit = 3 }).Count);
        Assert.Equal(2, LostLandRespawnPolicy.Decide([row], facts with { UsedSequences = ushort.MaxValue - 2 }).Count);
        Assert.Equal("MaxAliveReached", LostLandRespawnPolicy.Decide([row], facts with { Living = 4 }).Refusal);
        Assert.Equal("RunSummonLimitReached", LostLandRespawnPolicy.Decide([row], facts with { RunLimit = 2 }).Refusal);
        Assert.Equal("SequenceSpaceExhausted", LostLandRespawnPolicy.Decide([row], facts with { UsedSequences = ushort.MaxValue }).Refusal);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Lost_land_respawn_enforces_ready_bounds_alive_cap_cooldown_budget_zone_level_and_atomic_rollback()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var clock = new ManualClock(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
            var scope = TestRequired.TransactionScope();
            var runs = TestParties.Runs(scope, clock: clock);
            var layout = SyntheticLayout(summonMaxLimit: 3);
            var initialActor = new DungeonCellActorState(
                100, new DungeonRoomActor(HarborMob, 30, 0) { IsHostile = true },
                IsAiCharacter: false, IsDead: false, PendingLoot: [], IsMonster: true);
            var seed = new DungeonCellSeed(CellA, MapHarbor, 100, [initialActor], []);
            var run = runs.PreparePartyEntry(
                [new(Account, Character, 0, true)], layout, DungeonDifficulty.Normal, seed,
                DungeonRunId.New(), clock.GetUtcNow()).Run;
            var source = new SyntheticLostLandRoomSource();
            var service = new DungeonEntranceDomainService(
                runs,
                new DungeonSettlementRuleService(),
                new DungeonRoomRuleService(source, source, source, source, new DungeonRoomMechanismRuleService()),
                new NoLoot(),
                new FixedDrawMultipliers(),
                new LostLandDropRuleService(new LostLandDropRuleTests.Content()),
                clock,
                NullLogger<DungeonEntranceDomainService>.Instance);
            var requester = SelectedSessionIdentity.Create(Account, Character, new NetworkConnectionId("ll-respawn"), 1, 10011);
            var validRequest = new DungeonEntranceSummonRequest(0, HarborMob, 1, MapHarbor, CellA.X, CellA.Y, 5);

            // 1. Refused before room finishes loading (not ready).
            await using (var tx = scope.Begin())
            {
                Assert.False((await service.SummonAsync(requester, validRequest, default)).Accepted);
                await tx.CommitAsync(default);
            }

            Assert.NotNull(runs.TryMarkParticipantReady(Character, run.RunId, run.RoomVersion));

            // 2. Refused for malformed / mismatched / undeclared targets (including Chaser 59822).
            foreach (var bad in new[]
            {
                validRequest with { Kind = 1 },
                validRequest with { Count = 0 },
                validRequest with { MapId = MapForest },
                validRequest with { X = CellB.X, Y = CellB.Y },
                validRequest with { MonsterCode = ChaserCode },
            })
            {
                await using var tx = scope.Begin();
                Assert.False((await service.SummonAsync(requester, bad, default)).Accepted);
                await tx.CommitAsync(default);
            }

            // 3. Initial cell already has 1 living HarborMob; maxAlive is 2, so Count=5 clamps to 1.
            //    RelativeLevel=true with LevelValue=30 must resolve to zone level 30, NOT BasisLevel(85)+30=115.
            DungeonEntranceSummonResult first;
            await using (var tx = scope.Begin())
            {
                first = await service.SummonAsync(requester, validRequest, default);
                await tx.CommitAsync(default);
            }
            var spawned = Assert.Single(first.Actors);
            Assert.Equal(1, first.RequestId);
            Assert.Equal((HarborMob, (byte)0, (ushort)30), (spawned.MonsterCode, spawned.Grade, spawned.Level));
            Assert.NotEqual((ushort)100, spawned.Sequence);
            var standing = runs.Find(Character)!.CurrentCellState.FindActor(spawned.Sequence);
            Assert.NotNull(standing);
            Assert.True(standing!.IsMonster);
            Assert.True(standing.Actor.IsHostile);
            var modeState = Assert.IsType<DungeonRunModeState.LostLand>(runs.Find(Character)!.ModeState);
            Assert.Equal(1, modeState.DynamicSummonCount);

            // 4. Living count is now 2 == maxAlive: refused even after cooldown passes.
            clock.Advance(TimeSpan.FromSeconds(30));
            await using (var tx = scope.Begin())
            {
                Assert.False((await service.SummonAsync(requester, validRequest with { RequestId = 2 }, default)).Accepted);
                await tx.CommitAsync(default);
            }

            // 5. Kill the spawned actor, then verify cooldown blocks before 30s and allows at 30s.
            Assert.NotNull(runs.CommitActorDeathChange(runs.TryClaimActorDeath(Character, spawned.Sequence)!));
            // Cooldown started at t=0, we are already at t=30s; summon 1 more to re-arm cooldown at t=30s.
            DungeonEntranceSummonResult second;
            await using (var tx = scope.Begin())
            {
                second = await service.SummonAsync(requester, validRequest with { RequestId = 3, Count = 2 }, default);
                await tx.CommitAsync(default);
            }
            var spawned2 = Assert.Single(second.Actors);
            Assert.NotEqual(spawned.Sequence, spawned2.Sequence);
            Assert.NotNull(runs.CommitActorDeathChange(runs.TryClaimActorDeath(Character, spawned2.Sequence)!));

            clock.Advance(TimeSpan.FromSeconds(29));
            await using (var tx = scope.Begin())
            {
                Assert.False((await service.SummonAsync(requester, validRequest with { RequestId = 4, Count = 1 }, default)).Accepted);
                await tx.CommitAsync(default);
            }

            // 6. Transaction rollback leaves cell actors, summon count, and cooldown untouched.
            clock.Advance(TimeSpan.FromSeconds(1));
            var countBeforeRollback = runs.Find(Character)!.CurrentCellState.Actors.Count;
            await using (var tx = scope.Begin())
            {
                var rolledBack = await service.SummonAsync(requester, validRequest with { RequestId = 5, Count = 1 }, default);
                Assert.True(rolledBack.Accepted);
                // Dispose without CommitAsync -> rollback.
            }
            Assert.Equal(countBeforeRollback, runs.Find(Character)!.CurrentCellState.Actors.Count);
            Assert.Equal(2, Assert.IsType<DungeonRunModeState.LostLand>(runs.Find(Character)!.ModeState).DynamicSummonCount);

            // 7. Immediate retry after rollback succeeds and hits run-wide budget (3/3).
            DungeonEntranceSummonResult third;
            await using (var tx = scope.Begin())
            {
                third = await service.SummonAsync(requester, validRequest with { RequestId = 6, Count = 1 }, default);
                await tx.CommitAsync(default);
            }
            var spawned3 = Assert.Single(third.Actors);
            Assert.Equal(3, Assert.IsType<DungeonRunModeState.LostLand>(runs.Find(Character)!.ModeState).DynamicSummonCount);

            // 8. Run-wide budget exhausted (3/3): refused even after kill + cooldown.
            Assert.NotNull(runs.CommitActorDeathChange(runs.TryClaimActorDeath(Character, spawned3.Sequence)!));
            clock.Advance(TimeSpan.FromSeconds(30));
            await using (var tx = scope.Begin())
            {
                Assert.False((await service.SummonAsync(requester, validRequest with { RequestId = 7, Count = 1 }, default)).Accepted);
                await tx.CommitAsync(default);
            }

            // 9. Fresh run with large budget: refused once exploration time limit expires.
            runs.End(Character, run.RunId);
            var run2 = runs.PreparePartyEntry(
                [new(Account, Character, 0, true)], SyntheticLayout(summonMaxLimit: 3000), DungeonDifficulty.Normal, seed,
                DungeonRunId.New(), clock.GetUtcNow()).Run;
            Assert.NotNull(runs.TryMarkParticipantReady(Character, run2.RunId, run2.RoomVersion));
            clock.Advance(TimeSpan.FromSeconds(120));
            await using (var tx = scope.Begin())
            {
                Assert.False((await service.SummonAsync(requester, validRequest with { RequestId = 8, Count = 1 }, default)).Accepted);
                await tx.CommitAsync(default);
            }
        });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Lost_land_respawn_wire_command_0x0211_roundtrips_accepted_and_refused_payloads()
    {
        using var fixture = new ShopFixture(services =>
        {
            var source = new SyntheticLostLandRoomSource();
            services.AddSingleton<IDungeonRoomRuleService>(
                new DungeonRoomRuleService(source, source, source, source, new DungeonRoomMechanismRuleService()));
            services.AddSingleton<IMonsterDropDomainService>(new NoLoot());
            services.AddSingleton<ILostLandDropRuleService>(
                new LostLandDropRuleService(new LostLandDropRuleTests.Content()));
            services.AddDungeonRunsAs(provider => TestParties.Runs(
                provider.GetRequiredService<Dfo.Server.Abstractions.Transactions.IDomainTransactionAccessor>(),
                parties: provider.GetRequiredService<Dfo.Server.Abstractions.Parties.IPartyService>(),
                participation: provider.GetRequiredService<IDungeonParticipationDomainService>(),
                clock: provider.GetRequiredService<TimeProvider>(),
                activities: provider.GetRequiredService<Dfo.Server.Application.Activities.CharacterActivityStore>()));
        });
        var runs = fixture.Services.DungeonRuns();
        var layout = SyntheticLayout(summonMaxLimit: 3000);
        var run = fixture.InTransaction(() => runs.PreparePartyEntry(
            [new(fixture.Session.AccountId, fixture.Session.CharacterId, 0, true)],
            layout, DungeonDifficulty.Normal,
            new DungeonCellSeed(CellA, MapHarbor, 10, [], []),
            DungeonRunId.New(), fixture.Clock.GetUtcNow()).Run);
        TestGameplay.Run(fixture.Services, () =>
            Assert.NotNull(runs.TryMarkParticipantReady(fixture.Session.CharacterId, run.RunId, run.RoomVersion)));

        // Accepted 0x0211 request -> 15-byte response for n=1: [1, reqId(u32), 1, seq(u16), code(u32), grade(u8), level(u16)]
        await EffectRequestTransport.SendRaw(fixture, new GameMessageMetadata(1, 0x0211, 0, 21),
            Build0211Request(0, HarborMob, requestId: 42, MapHarbor, CellA.X, CellA.Y, count: 1));
        var accepted = fixture.Sender.Messages.OfType<Dfo.Server.Protocol.Game.EntranceSummon.EntranceSummonResponse>()
            .Select(Dfo.Server.Protocol.Game.EntranceSummon.EntranceSummonPayloadCodec.Encode)
            .Single();
        Assert.Equal(15, accepted.Length);
        Assert.Equal(1, accepted[0]);
        Assert.Equal(42, BinaryPrimitives.ReadInt32LittleEndian(accepted.AsSpan(1, 4)));
        Assert.Equal(1, accepted[5]);
        var assignedSeq = BinaryPrimitives.ReadUInt16LittleEndian(accepted.AsSpan(6, 2));
        Assert.NotEqual((ushort)0, assignedSeq);
        Assert.Equal(HarborMob, BinaryPrimitives.ReadInt32LittleEndian(accepted.AsSpan(8, 4)));
        Assert.Equal(0, accepted[12]);
        Assert.Equal((ushort)30, BinaryPrimitives.ReadUInt16LittleEndian(accepted.AsSpan(13, 2)));

        // Refused 0x0211 request (Chaser 59822) -> 6-byte refusal: [0, reason=1, reqId(u32)]
        await EffectRequestTransport.SendRaw(fixture, new GameMessageMetadata(1, 0x0211, 0, 22),
            Build0211Request(0, ChaserCode, requestId: 43, MapHarbor, CellA.X, CellA.Y, count: 1));
        var refused = fixture.Sender.Messages.OfType<Dfo.Server.Protocol.Game.EntranceSummon.EntranceSummonResponse>()
            .Select(Dfo.Server.Protocol.Game.EntranceSummon.EntranceSummonPayloadCodec.Encode)
            .Last();
        Assert.Equal(new byte[] { 0x00, 0x01, 43, 0, 0, 0 }, refused);
    }

    [SkippableFact]
    public async Task Real_lost_land_maps_respawn_at_zone_level_drop_crystals_charge_fever_and_reject_chaser_and_undeclared_targets()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        await using var fixture = new LearningFixture(useArchive: true, configure: services =>
            services.AddSingleton(new Dfo.Server.Infrastructure.Content.PvfContentOptions { ArchivePath = ContentArchive.Path }));
        await fixture.SeedAsync();
        fixture.Services.GetRequiredService<IIndependentDropRuleService>().Initialize();
        fixture.Services.GetRequiredService<IExtraDropRuleService>().Initialize();
        fixture.Services.GetRequiredService<IMonsterDeclaredDropRuleService>().Initialize();
        fixture.Services.GetRequiredService<IWorldDropRuleService>().Initialize();

        var clock = new ManualClock(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
        var layoutBase = await fixture.Services.GetRequiredService<ILostLandRuleService>()
            .LayoutAsync(DungeonEntryFacts.None, 17, default);
        Assert.Equal(3000, Assert.IsType<DungeonRunMode.LostLand>(layoutBase.Mode).Plan.SummonMonsterMaxLimit);

        var rooms = fixture.Services.GetRequiredService<IDungeonRoomRuleService>();
        var loot = fixture.Services.GetRequiredService<IMonsterDropDomainService>();
        var multipliers = fixture.Services.GetRequiredService<IDropDrawMultiplierDomainService>();
        var lostLandDrops = fixture.Services.GetRequiredService<ILostLandDropRuleService>();
        var requester = SelectedSessionIdentity.Create(Account, Character, new NetworkConnectionId("ll-pvf"), 1, 10011);

        await TestGameplay.RunAsync(fixture.Services, async () =>
        {
            var runs = TestParties.Runs(fixture.Scope, clock: clock);
            var entrances = new DungeonEntranceDomainService(
                runs, new DungeonSettlementRuleService(), rooms, loot, multipliers, lostLandDrops, clock,
                NullLogger<DungeonEntranceDomainService>.Instance);

            async Task<DungeonEntranceSummonResult> SummonInRoomAsync(
                MazeCell cell, int mapId, int code, byte count = 1, int reqId = 1)
            {
                if (runs.Find(Character) is { } existing) runs.End(Character, existing.RunId);
                var layout = layoutBase with { StartCell = cell, StartRoomMapId = mapId };
                var seed = new DungeonCellSeed(cell, mapId, 100, [], []);
                var run = runs.PreparePartyEntry([new(Account, Character, 0, true)], layout, 0, seed,
                    DungeonRunId.New(), clock.GetUtcNow()).Run;
                Assert.NotNull(runs.TryMarkParticipantReady(Character, run.RunId, run.RoomVersion));
                await using var tx = fixture.Scope.Begin();
                var result = await entrances.SummonAsync(requester,
                    new(0, code, reqId, mapId, cell.X, cell.Y, count), default);
                await tx.CommitAsync(default);
                return result;
            }

            // 1. Death Harbor MAP 11200 (RelativeLevel=true, LevelValue=30) -> exact Lv 30, NOT 115.
            var harbor = await SummonInRoomAsync(new(9, 6), 11200, 69639, count: 2, reqId: 10);
            Assert.Equal(2, harbor.Actors.Count);
            Assert.All(harbor.Actors, a => Assert.Equal((ushort)30, a.Level));

            // 2. Disappeared Town MAP 38057 (RelativeLevel=true, LevelValue=60) -> exact Lv 60, NOT 145.
            var town = await SummonInRoomAsync(new(4, 4), 38057, 69656, count: 1, reqId: 11);
            Assert.Equal((ushort)60, Assert.Single(town.Actors).Level);

            // 3. Snowflower Mountain MAP 38014 Collect_Tree respawn monster 69633 -> Lv 45.
            var tree = await SummonInRoomAsync(new(6, 4), 38014, 69633, count: 1, reqId: 12);
            Assert.Equal((ushort)45, Assert.Single(tree.Actors).Level);

            // 4. Forest MAP 38030 named monster 59803 -> IsNamedMonster=true, Lv 45, drops 6..8 Red Crystals & charges Fever.
            var forest = await SummonInRoomAsync(new(2, 6), 38030, 59803, count: 1, reqId: 13);
            var named = Assert.Single(forest.Actors);
            Assert.Equal((ushort)45, named.Level);
            var standing = runs.Find(Character)!.CurrentCellState.FindActor(named.Sequence)!;
            Assert.True(standing.IsNamedMonster);
            var death = runs.CommitActorDeathChange(runs.TryClaimActorDeath(Character, named.Sequence)!)!;
            var redCrystals = death.AddedGroundItems.Where(i => i.ItemId == 10092845).Sum(i => i.Count);
            Assert.InRange(redCrystals, 6, 8);
            Assert.NotNull(death.LostLandFeverPercent);
            Assert.True(death.LostLandFeverPercent!.Value > 0);

            // 5. Chaser 59822 (local PO spawn) and MAP 11225 missing-from-table 69607 are refused.
            Assert.False((await SummonInRoomAsync(new(9, 6), 11200, ChaserCode, count: 1, reqId: 14)).Accepted);
            Assert.False((await SummonInRoomAsync(new(3, 8), 11225, 69607, count: 1, reqId: 15)).Accepted);
        });
    }

    private static byte[] Build0211Request(ushort kind, int code, int requestId, int mapId, ushort x, ushort y, byte count)
    {
        var body = new byte[19];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(0, 2), kind);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(2, 4), code);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(6, 4), requestId);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(10, 4), mapId);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(14, 2), x);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(16, 2), y);
        body[18] = count;
        return body;
    }

    private static DungeonLayout SyntheticLayout(int summonMaxLimit) =>
        new(4000, 0, 10, 10, CellA, new(9, 0), MapHarbor, 17,
            new Dictionary<MazeCell, DungeonCellDefinition>
            {
                [CellA] = DungeonCellDefinition.Fixed(MapHarbor),
                [CellB] = DungeonCellDefinition.Fixed(MapForest),
            }, BasisLevel: 85)
        {
            Mode = new DungeonRunMode.LostLand(new(120, 1200, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2), [], [])
            {
                SummonMonsterMaxLimit = summonMaxLimit,
            }),
            ConsumesFatigue = false,
            NoGiveupPenalty = true,
        };

    private sealed class SyntheticLostLandRoomSource : IDungeonRoomActorSource, IDungeonRoomDropSource,
        IObjectDropRuleService, IDungeonRoomObjectSource
    {
        public ValueTask<IReadOnlyList<DungeonRoomActor>> GetAsync(int id, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<DungeonRoomActor>>([]);

        public ValueTask<DungeonMapActorDeclarations> GetDeclarationsAsync(int mapId, CancellationToken ct) =>
            ValueTask.FromResult(mapId switch
            {
                MapHarbor => new DungeonMapActorDeclarations(
                [
                    new(HarborMob, DungeonActorSpawnSource.ConditionalSummon, 0)
                    {
                        RelativeLevel = true,
                        LevelValue = 30,
                        Rank = 0,
                        Parameters = [1500, 2, 30],
                    },
                ], []),
                MapForest => new DungeonMapActorDeclarations(
                [
                    new(ForestNamed, DungeonActorSpawnSource.ConditionalSummon, 0)
                    {
                        RelativeLevel = false,
                        LevelValue = 45,
                        Rank = 0,
                        Parameters = [1500, 1, 80],
                    },
                ], []),
                _ => new DungeonMapActorDeclarations([], []),
            });

        public ValueTask<IReadOnlyList<ObjectDropDefinition>> GetAsync(int dungeon, int map, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<ObjectDropDefinition>>([]);
        public IReadOnlyList<DungeonRoomDrop> Draw(IReadOnlyList<ObjectDropDefinition> definitions, DungeonCellCreationContext context) => [];
        public ValueTask<IReadOnlyList<DungeonRoomObject>> GetObjectsAsync(int map, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<DungeonRoomObject>>([]);
    }

    private sealed class NoLoot : IMonsterDropDomainService
    {
        public IReadOnlyList<RolledDrop> GeneratePersonalIndependent(int id, MonsterDropContext context,
            byte playerLevel, byte recipientSlot, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<IReadOnlyList<RolledDrop>> GenerateIndependentAsync(int monsterId, MonsterDropContext context, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<RolledDrop>>([]);
        public ValueTask<IReadOnlyList<RolledDrop>> GeneratePersonalAsync(int monsterId, CharacterId characterId,
            MonsterDropContext context, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<RolledDrop>>([]);
        public ValueTask<IReadOnlyList<RolledDrop>> GenerateGroundAsync(int monsterId, MonsterDropContext context,
            CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<RolledDrop>>([]);
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => this.now;
        public void Advance(TimeSpan delta) => this.now += delta;
    }
}
