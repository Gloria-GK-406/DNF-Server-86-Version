using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Protocol.Game.CharacterBuffs;

namespace Dfo.Server.Protocol.Tests.Game;

[Trait("Category", "Unit")]
public sealed class ForestBuffProjectionTests
{
    [Fact]
    public void A_kill_announces_only_the_new_buff_and_departure_clears_the_complete_list()
    {
        MazeCell cell = new(0, 0);
        var layout = new DungeonLayout(2009, 0, 1, 1, cell, cell, 17098, 1,
            new Dictionary<MazeCell, DungeonCellDefinition> { [cell] = DungeonCellDefinition.Fixed(17098) });
        layout = layout with { BuffByMonsterCode = layout.BuffByMonsterCode.Add(56610, 27).Add(56606, 25) };
        var run = new DungeonRunState(layout, cell, 17098, new HashSet<MazeCell> { cell }, DateTimeOffset.UnixEpoch,
            CurrentCellState: new(cell, 17098, 0, 1, [], []))
        {
            Kills = [new(new(cell, 1), 56610, 19, 0), new(new(cell, 2), 56606, 19, 0)],
        };
        var change = new DungeonActorDeathChange(run, new(cell, 2), 2, 2, [], true, []);
        Assert.Empty(DungeonBuffProjection.MonsterKillFrames(change));
        Assert.Collection(DungeonBuffProjection.MonsterKillFrames(change with { AddedMonsterBuff = 25 }),
            message => Assert.Equal(new CharacterBuffAdded(25, 0), message),
            message => Assert.Equal([27, 25], Assert.IsType<CharacterDungeonBuffs>(message).BuffIds));
        Assert.Collection(DungeonBuffProjection.ClearFrames(run with { IsSettled = true }, new(1)),
            message => Assert.Equal(new CharacterBuffRemoved(27), message),
            message => Assert.Equal(new CharacterBuffRemoved(25), message),
            message => Assert.Empty(Assert.IsType<CharacterDungeonBuffs>(message).BuffIds));
    }
}
