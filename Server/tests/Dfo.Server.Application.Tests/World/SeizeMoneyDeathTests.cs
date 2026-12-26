using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.World;

[Trait("Category", "Unit")]
public sealed class SeizeMoneyDeathTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Boss_death_waits_for_reports_once_and_stale_expiry_cannot_consume_loot(bool reportAll)
    {
        await TestGameplay.RunAsync(async () =>
        {
            var scope = TestRequired.TransactionScope();
            var runs = TestParties.Runs(scope);
            var timers = (DungeonRunStore.TimerService)runs.Service<IDungeonRunTimerDomainService>();
            CharacterId leader = new(1);
            MazeCell boss = new(7, 0);
            var layout = new DungeonLayout(2011, 0, 8, 2, boss, boss, 17136, 7,
                new Dictionary<MazeCell, DungeonCellDefinition> { [boss] = DungeonCellDefinition.Fixed(17136) })
                { SeizeMoneyHiddenBoss = new(7, 1) };
            var seed = new DungeonCellSeed(boss, 17136, 100,
                [new(100, new DungeonRoomActor(69275, 39, 3), false, false, []),
                 new(101, new DungeonRoomActor(65308, 39, 0), false, false, []),
                 new(102, new DungeonRoomActor(63515, 39, 0), false, false, [])], []);
            var start = DateTimeOffset.UnixEpoch;
            runs.PreparePartyEntry([new(new(1), leader, 0, true)], layout, DungeonDifficulty.Adventure, seed,
                DungeonRunId.New(), start);
            var death = runs.TryClaimActorDeath(leader, 100)! with { OccurredAt = start };
            Assert.False(runs.WillClearMap(death));
            var change = Assert.IsType<DungeonActorDeathChange>(runs.CommitActorDeathChange(death));
            Assert.Empty(change.AutoKilledActorSequences);
            Assert.False(change.Run.MayLeaveCurrentRoom);
            Assert.Null(runs.TryClaimActorDeath(leader, 100));
            var deadline = Assert.Single(timers.PendingSeizeMoney());
            Assert.Equal(start.AddMilliseconds(500), deadline.At);
            Task<IReadOnlyList<ushort>> Expire(SeizeMoneyDeadline target, DateTimeOffset at) =>
                TestUseCase.RunAsync(scope, () => ValueTask.FromResult(timers.StageSeizeMoneyExpiry(target, at)));
            Assert.Empty(await Expire(deadline, start.AddMilliseconds(499)));
            Assert.Empty(await Expire(deadline with { RoomVersion = deadline.RoomVersion + 1 }, deadline.At));
            Assert.NotNull(runs.CommitActorDeathChange(runs.TryClaimActorDeath(leader, 101)!));
            Assert.Equal(deadline, Assert.Single(timers.PendingSeizeMoney()));
            if (reportAll)
            {
                Assert.NotNull(runs.CommitActorDeathChange(runs.TryClaimActorDeath(leader, 102)!));
                Assert.Empty(timers.PendingSeizeMoney());
            }
            else
                Assert.Equal(new ushort[] { 102 }, await Expire(deadline, deadline.At));
            Assert.True(runs.Find(leader)!.IsCleared);
            Assert.Null(runs.TryClaimActorDeath(leader, 102));
            Assert.Empty(await Expire(deadline, deadline.At));
            Assert.Empty(timers.PendingSeizeMoney());
        });
    }
}
