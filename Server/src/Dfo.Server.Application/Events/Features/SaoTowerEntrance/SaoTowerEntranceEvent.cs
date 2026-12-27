using Dfo.Server.Abstractions.Events;
using Dfo.Server.Data.Events;

namespace Dfo.Server.Application.Events;

// A21 filters SAO entrances unless EVENT_INFO contains this activity.
internal sealed class SaoTowerEntranceEvent : IManagedEventDeclaration
{
    public static ManagedEventDefinition Definition { get; } = new(214,
        "sao-tower-entrance", new(0, "initial", false, "艾恩葛朗特", "SAO塔", "活动开启后可挑战艾恩葛朗特。全服共享楼层进度，每层首通队伍可获得奖励。", "", "", null, null), SupportsNewSeason: false)
    {
        Calendar = [new() { LinkKey = "sao aincrad event/0/0" }],
    };
}
