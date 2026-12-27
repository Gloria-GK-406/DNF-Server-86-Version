using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Raids;

namespace Dfo.Server.Application.Raids;

internal sealed class AntonRaidRuleService(IAntonRaidContentSource source, IPartyModeRuleService partyRules)
{
    private const int EnergyDungeon = 218;
    private const int SmallBattery = 18865;
    private const uint SmallDrain = 100;
    private const uint LargeDrain = 3000;
    private const int AdmissionQuestId = 12829;
    private const int DailyPhaseClearQuestId = 12830;

    internal const int ChannelEventId = 181;
    internal const byte SquadCount = 10;
    internal static readonly TimeSpan ApprovalLifetime = TimeSpan.FromSeconds(60);

    internal AntonRaidRules Current => source.Load();

    internal static bool CanEnterChannel(IReadOnlyList<ClearedQuest> clearedQuests) =>
        clearedQuests.Any(quest => quest.QuestId == AdmissionQuestId);

    internal static bool LimitsPhaseClearQuestProgressToOncePerDay(int questId) =>
        questId == DailyPhaseClearQuestId;

    internal bool SupportsDungeon(int dungeonId) =>
        Current.Phases.Any(phase => phase.Maps.Any(map => map.DungeonId == dungeonId));

    internal bool HasRecruitmentSpace(int members) => Fits(Current, members + 1);

    internal bool HasSquadSpace(int members) => members < partyRules.MaximumCapacity;

    internal static bool CanStartWith(AntonRaidRules rules, int members) =>
        members >= rules.MinimumMembers && Fits(rules, members);

    private static bool Fits(AntonRaidRules rules, int members) => members <= rules.MaximumMembers;

    internal static AntonRaidShieldRule? ShieldFor(AntonRaidRules rules, byte phase) =>
        phase == 1 && rules.Symbols.TryGetValue("[BLACK VOLCANO BARRIER]", out var symbol)
            ? new(symbol, DungeonId: 219, Ceiling: 10_000, RecoveryIntervalSeconds: 1,
                ChargeRate: rules.ShieldChargeRate, InfectedChargeRate: rules.InfectedShieldChargeRate)
            : null;

    // Egeneu destroys the large battery (18864). Only the confirmed clear settles it,
    // regardless of whether the client reports the script effect before or after the kill.
    internal static uint? ShieldDrainOnClear(int dungeonId) => dungeonId == EnergyDungeon ? LargeDrain : null;

    internal static AntonRaidShieldDrain? ReportedShieldDrain(AntonRaidRules rules, int dungeonId,
        ImmutableArray<DungeonObjectSpawn> spawns, MazeCell cell, uint operand, AntonRaidShieldOperation operation)
    {
        if (operation != AntonRaidShieldOperation.Drain)
            return null;
        if (dungeonId != EnergyDungeon)
            return rules.Hatcheries.Contains(dungeonId) && operand is 500 or 1000
                ? new(operand, BatteryCell: null) : null;

        // 0x0297 has no instance ID. EnergyCut places at most one small battery per cell.
        return operand == SmallDrain && spawns.Any(spawn => spawn.Cell == cell && spawn.ObjectId == SmallBattery)
            ? new(SmallDrain, cell) : null;
    }

    internal static bool GrantsExtraCoins(AntonRaidBuffRule rule) => rule.Type == 0;

    internal static bool ExtendsAttack(AntonRaidBuffRule rule) => rule.Type == 1;

    internal static int HatcheryAt(int room) => room switch
    {
        19100 => 224,
        19103 => 221,
        19116 => 223,
        19119 => 222,
        _ => 0,
    };
}

internal readonly record struct AntonRaidShieldDrain(uint Amount, MazeCell? BatteryCell);

internal sealed record AntonRaidShieldRule(uint Symbol, int DungeonId, uint Ceiling,
    int RecoveryIntervalSeconds, int ChargeRate, int InfectedChargeRate)
{
    // A21 reads this switch independently of the gauge. It is absent from anton.etc.symbol.
    internal const uint OpenState = 111;
}
