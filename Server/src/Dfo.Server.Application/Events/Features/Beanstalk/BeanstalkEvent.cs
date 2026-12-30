using Dfo.Server.Abstractions.Events;
using Dfo.Server.Data.Events;

namespace Dfo.Server.Application.Events;

internal sealed class BeanstalkEvent(BeanstalkRuleService rules) : IManagedEventDeclaration, IManagedEventDynamicSurface,
    IManagedEventActivationCheck
{
    public static ManagedEventDefinition Definition { get; } = new(2334, "beanstalk",
        new(0, "initial", false, "勇士与魔豆", "勇士与魔豆",
            "通关推荐地下城收集魔豆藤叶，合成药剂培育豆藤。成熟后单人挑战巨人之足，收集金蛋换奖。",
            "", "", null, null), SupportsNewSeason: true)
    {
        Calendar = [new()],
    };

    public ValueTask<ManagedEventAvailability> CheckAvailabilityAsync(EventConfiguration configuration,
        bool prepareState, CancellationToken ct) =>
        ValueTask.FromResult(new ManagedEventAvailability(configuration.Revision == 0 && !prepareState || rules.HasItems
            ? null : "PVF 缺少唯一的魔豆藤培养药剂及其合成配方。"));

    public EventInfo[] ProjectCalendar(EventConfiguration configuration, EventInfo[] declared) =>
        [declared[0] with { Beanstalk = rules.CalendarFacts() }];
}
