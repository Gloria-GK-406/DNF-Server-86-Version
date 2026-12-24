using System.Collections.Immutable;
using Dfo.Server.Data.World;
using Dfo.Server.Abstractions.World;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.World;

/// <summary>
/// Authorizes and stages CMD 0x0211 (<c>SUMMON_MONSTER</c>) requests for the two A21 enqueue paths:
/// boss room entrance conditions (0x01193290 after NOTI 0x0138) and Lost Land passive-object
/// respawns (0x02695050 <c>[IS RESPAWN MONSTER] 1</c>).
/// </summary>
internal sealed class DungeonEntranceDomainService(
    IDungeonRunCombatDomainService runs,
    IDungeonSettlementRuleService settlementRules,
    IDungeonRoomRuleService rooms,
    IMonsterDropDomainService loot, IDropDrawMultiplierDomainService drawMultipliers,
    ILostLandDropRuleService lostLandDrops, TimeProvider clock,
    ILogger<DungeonEntranceDomainService> logger) : IDungeonEntranceDomainService
{
    public ValueTask<DungeonEntranceSummonResult> SummonAsync(SelectedSessionIdentity requester,
        DungeonEntranceSummonRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(request);
        var run = runs.Find(requester.CharacterId);
        if (run is null) return ValueTask.FromResult(Refused(requester, null, request, "NoRun"));
        if (run.Layout.Mode is DungeonRunMode.LostLand { Plan: var lostLand })
            return SummonLostLandRespawnAsync(requester, run, lostLand, request, cancellationToken);
        if (run.Layout.EntrancePlan is { } plan)
            return SummonBossEntranceAsync(requester, run, plan, request, cancellationToken);
        return ValueTask.FromResult(Refused(requester, run, request, "NoEntrancePlan"));
    }

    private DungeonEntranceSummonResult Refused(SelectedSessionIdentity requester, DungeonRunState? run,
        DungeonEntranceSummonRequest request, string reason)
    {
        logger.LogInformation("Entrance summon refused character={CharacterId} run={RunId} code={Code} map={MapId} reason={Reason}",
            requester.CharacterId, run?.RunId, request.MonsterCode, request.MapId, reason);
        return new(request.RequestId, []);
    }

    private async ValueTask<DungeonEntranceSummonResult> SummonBossEntranceAsync(
        SelectedSessionIdentity requester, DungeonRunState run, DungeonEntrancePlan plan,
        DungeonEntranceSummonRequest request, CancellationToken cancellationToken)
    {
        if (!run.Participants.Any(member => member.CharacterId == requester.CharacterId && member.IsLeader))
            return Refused(requester, run, request, "NotLeader");
        if (request.Kind != 0 || request.Count == 0 || request.MonsterCode != plan.SummonCode
            || request.MapId != run.CurrentRoomMapId)
            return Refused(requester, run, request, "RequestMismatch");
        if (!settlementRules.IsEntranceConditionMet(plan,
                [.. run.Kills.Select(kill => new DungeonEntranceKill(kill.MonsterCode, kill.Actor.Cell))]))
            return Refused(requester, run, request, "TargetsOutstanding");
        // Once per run: a summoned monster is either still standing in this room or among the kills.
        if (run.Kills.Any(kill => kill.MonsterCode == plan.SummonCode)
            || run.CurrentCellState.Actors.Any(actor => actor.Actor.Code == plan.SummonCode))
            return Refused(requester, run, request, "AlreadySummoned");
        var templates = await rooms.DescribeConditionalSummonsAsync(run.Layout, run.CurrentRoomMapId,
            plan.SummonCode, cancellationToken).ConfigureAwait(false);
        if (templates.Count == 0) return Refused(requester, run, request, "MapDeclaresNoSummon");

        var used = run.CurrentCellState.Actors.Select(actor => actor.Sequence).ToHashSet();
        var sequenceCapacity = ushort.MaxValue - used.Count;
        if (sequenceCapacity <= 0) return Refused(requester, run, request, "SequenceSpaceExhausted");
        var count = Math.Min(Math.Min(Math.Min(request.Count, templates.Count), Math.Max(plan.SummonCount, 1)), sequenceCapacity);
        var next = (ushort)(used.Count == 0 ? run.CurrentCellState.FirstActorSequence : used.Max());
        var participants = run.Participants.Select(member => new MonsterDropParticipant(member.AccountId, member.CharacterId))
            .ToImmutableArray();
        var multipliers = await drawMultipliers.CurrentAsync(cancellationToken).ConfigureAwait(false);
        var actors = new List<DungeonCellActorState>();
        foreach (var template in templates.Take(count))
        {
            do next = unchecked((ushort)(next + 1)); while (next == 0 || used.Contains(next));
            used.Add(next);
            var context = new MonsterDropContext(run.RunId, run.Layout.DungeonId, run.Layout.Seed, run.CurrentCell,
                run.CurrentRoomMapId, run.Difficulty, next, template.Level, template.ActorType, requester.CharacterId,
                participants, multipliers)
            {
                RandomDropCount = template.RandomDropCount,
                DimensionOrdinaryEntrants = (run.Layout.Mode as DungeonRunMode.Dimension)?.OrdinaryEntrants,
            };
            var pending = new List<RolledDrop>();
            if (run.Layout.Mode is not DungeonRunMode.AntonRaid)
            {
                pending.AddRange(await loot.GenerateGroundAsync(template.Code, context, cancellationToken).ConfigureAwait(false));
                foreach (var participant in participants)
                    pending.AddRange(await loot.GeneratePersonalAsync(template.Code, participant.CharacterId, context,
                        cancellationToken).ConfigureAwait(false));
            }
            actors.Add(new(next, template with { IsHostile = true }, IsAiCharacter: false, IsDead: false, pending));
        }
        if (!runs.StageDynamicCell(run.RunId, run.RoomVersion, run.CurrentCellState.Revision, actors,
                run.CurrentCellState.MechanismBlocksClear))
            return Refused(requester, run, request, "RoomChanged");
        logger.LogInformation("Entrance summon staged character={CharacterId} run={RunId} room={MapId} code={Code} sequences={Sequences}",
            requester.CharacterId, run.RunId, run.CurrentRoomMapId, plan.SummonCode,
            string.Join(",", actors.Select(actor => actor.Sequence)));
        return new(request.RequestId, [.. actors.Select(actor =>
            new DungeonEntranceSummoned(actor.Sequence, actor.Actor.Code, actor.Actor.ActorType, actor.Actor.Level))]);
    }

    private async ValueTask<DungeonEntranceSummonResult> SummonLostLandRespawnAsync(
        SelectedSessionIdentity requester, DungeonRunState run, LostLandEntryPlan plan,
        DungeonEntranceSummonRequest request, CancellationToken cancellationToken)
    {
        if (!run.ReadyParticipants.Contains(requester.CharacterId))
            return Refused(requester, run, request, "NotReady");
        if (run.ModeState is not DungeonRunModeState.LostLand state)
            return Refused(requester, run, request, "NoLostLandState");
        var now = clock.GetUtcNow();
        if (state.Exploration is not { } exploration || exploration.HasExpired(now))
            return Refused(requester, run, request, "LostLandExpired");
        if (request.Kind != 0 || request.Count == 0 || request.MonsterCode <= 0
            || request.MapId != run.CurrentRoomMapId
            || request.X != run.CurrentCell.X || request.Y != run.CurrentCell.Y)
            return Refused(requester, run, request, "RequestMismatch");

        var templates = await rooms.DescribeConditionalSummonsAsync(run.Layout, run.CurrentRoomMapId,
            request.MonsterCode, cancellationToken).ConfigureAwait(false);
        if (templates.Count == 0)
            return Refused(requester, run, request, "MapDeclaresNoSummon");

        var template = templates[0];
        if (template.Declaration is not { Parameters.Count: >= 3 } declaration)
            return Refused(requester, run, request, "InvalidSummonDeclaration");
        // A21 0x02AC06F0 / 0x00E444C0: Parameters[1] = maxCount (+0x3a -> +0x50), Parameters[2] = cooldownSec (+0x3c * 1000).
        var maxAlive = declaration.Parameters[1];
        var cooldownSeconds = declaration.Parameters[2];
        if (maxAlive <= 0 || cooldownSeconds < 0)
            return Refused(requester, run, request, "InvalidSummonDeclaration");

        var summonKey = new LostLandSummonKey(run.CurrentCell, request.MonsterCode);
        if (cooldownSeconds > 0
            && state.LastSummons.TryGetValue(summonKey, out var lastSummonedAt)
            && now - lastSummonedAt < TimeSpan.FromSeconds(cooldownSeconds))
            return Refused(requester, run, request, "CooldownActive");

        var living = run.CurrentCellState.Actors.Count(actor =>
            !actor.IsDead && !actor.IsAiCharacter && actor.Actor.Code == request.MonsterCode);
        var aliveCapacity = maxAlive - living;
        if (aliveCapacity <= 0)
            return Refused(requester, run, request, "MaxAliveReached");

        var runBudget = plan.SummonMonsterMaxLimit - state.DynamicSummonCount;
        if (runBudget <= 0)
            return Refused(requester, run, request, "RunSummonLimitReached");

        var used = run.CurrentCellState.Actors.Select(actor => actor.Sequence).ToHashSet();
        var sequenceCapacity = ushort.MaxValue - used.Count;
        if (sequenceCapacity <= 0)
            return Refused(requester, run, request, "SequenceSpaceExhausted");

        var count = Math.Min(Math.Min(request.Count, aliveCapacity), Math.Min(runBudget, sequenceCapacity));
        var next = (ushort)(used.Count == 0 ? run.CurrentCellState.FirstActorSequence : used.Max());
        var participants = run.Participants.Select(member => new MonsterDropParticipant(member.AccountId, member.CharacterId))
            .ToImmutableArray();
        var multipliers = await drawMultipliers.CurrentAsync(cancellationToken).ConfigureAwait(false);
        var hostileTemplate = template with { IsHostile = true };
        var describedBase = rooms.Describe([hostileTemplate])[0];
        var described = describedBase with
        {
            IsNamedMonster = describedBase.IsNamedMonster || run.Layout.NamedMonsterCodes.Contains(template.Code),
        };
        var cellContext = new DungeonCellCreationContext(
            run.RunId, run.Layout, run.CurrentCell, run.CurrentRoomMapId,
            run.Difficulty, run.StartedAt, run.Participants)
        {
            DrawMultipliers = multipliers,
        };

        var actors = new List<DungeonCellActorState>(count);
        for (var i = 0; i < count; i++)
        {
            do next = unchecked((ushort)(next + 1)); while (next == 0 || used.Contains(next));
            used.Add(next);
            var dropContext = new MonsterDropContext(run.RunId, run.Layout.DungeonId, run.Layout.Seed, run.CurrentCell,
                run.CurrentRoomMapId, run.Difficulty, next, hostileTemplate.Level, hostileTemplate.ActorType,
                requester.CharacterId, participants, multipliers)
            {
                RandomDropCount = hostileTemplate.RandomDropCount,
            };
            var pending = new List<RolledDrop>(
                await loot.GenerateGroundAsync(hostileTemplate.Code, dropContext, cancellationToken).ConfigureAwait(false));
            foreach (var participant in participants)
                pending.AddRange(await loot.GeneratePersonalAsync(hostileTemplate.Code, participant.CharacterId,
                    dropContext, cancellationToken).ConfigureAwait(false));
            var lostLandDrop = await lostLandDrops.PrepareAsync(cellContext, described, next, cancellationToken)
                .ConfigureAwait(false);
            pending.AddRange(lostLandDrop.Regular);
            actors.Add(new(next, hostileTemplate, IsAiCharacter: false, IsDead: false, pending, IsMonster: true)
            {
                IsNamedMonster = described.IsNamedMonster,
                LostLandBonus = lostLandDrop.Bonus,
            });
        }

        if (!runs.StageLostLandRespawn(run.RunId, run.RoomVersion, run.CurrentCellState.Revision,
                actors, summonKey, now))
            return Refused(requester, run, request, "RoomChanged");

        logger.LogInformation(
            "LostLand respawn staged character={CharacterId} run={RunId} room={MapId} cell={Cell} code={Code} sequences={Sequences}",
            requester.CharacterId, run.RunId, run.CurrentRoomMapId, run.CurrentCell, request.MonsterCode,
            string.Join(",", actors.Select(actor => actor.Sequence)));
        return new(request.RequestId, [.. actors.Select(actor =>
            new DungeonEntranceSummoned(actor.Sequence, actor.Actor.Code, actor.Actor.ActorType, actor.Actor.Level))]);
    }
}
