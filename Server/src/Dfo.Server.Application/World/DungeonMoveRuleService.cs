using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;

namespace Dfo.Server.Application.World;

/// <summary>One request to change rooms, over the run as it stood when it was asked.</summary>
/// <param name="Target">The requested cell; once routed, the cell the move leads to.</param>
internal readonly record struct DungeonMove(DungeonRunState Run, MazeCell Target, DungeonMoveCause Cause, DateTimeOffset At);

/// <summary>What must hold between the current room and the destination.</summary>
internal enum DungeonPassage : byte
{
    /// <summary>A door to a neighbouring cell, or a warp the maze declares.</summary>
    Door,

    /// <summary>A route the maze joins, however far apart its two cells are.</summary>
    Link,

    /// <summary>The kind carries the party there; no door is asked for and none names the entrance.</summary>
    Carried,
}

/// <summary>Where a move leads and what the run's kind settles with it, or why the kind turns it down.</summary>
internal sealed record DungeonMoveRoute(MazeCell Destination, DungeonPassage Passage)
{
    public string? Refusal { get; private init; }

    /// <summary>The mode state the move leaves behind; null keeps the current one.</summary>
    public DungeonRunModeState? NextModeState { get; init; }

    public bool RevivesParty { get; init; }

    public static DungeonMoveRoute Refused(MazeCell requested, string reason) =>
        new(requested, DungeonPassage.Door) { Refusal = reason };
}

/// <summary>Everything one kind of run decides about changing rooms.</summary>
/// <remarks>
/// <see cref="DungeonVisitDomainService"/> asks while it prepares the destination and <see cref="DungeonRunStore"/> asks
/// again under the run lock; both own the checks every run shares and call a member at the point its summary names. The
/// order is part of the contract: it decides which refusal is reported. A new kind of move is a rule here, and a
/// <see cref="DungeonMoveCause"/> when something other than a door asks for it.
/// </remarks>
internal abstract class DungeonMoveRule
{
    /// <summary>Preparation and lock: resolves the destination, before anything is asked about the cell or its door.</summary>
    public virtual DungeonMoveRoute Route(DungeonMove move) => move.Cause switch
    {
        DungeonMoveCause.Door => new(move.Target, DungeonPassage.Door),
        DungeonMoveCause.LostLandItem => DungeonMoveRoute.Refused(move.Target, "InvalidLostLandDestination"),
        DungeonMoveCause.SeaChaseResult => DungeonMoveRoute.Refused(move.Target, "OutsideSeaChaseOpening"),
    };

    /// <summary>Preparation only: the destination is in the maze; its door has not been checked.</summary>
    public virtual bool RefusesPreparation(DungeonMove move) => false;

    /// <summary>Lock: before the mover, the run identity and the room version are looked at.</summary>
    public virtual string? RefuseDeparture(DungeonMove move) => null;

    /// <summary>Lock: the move is routed; warps, distance and doors have not been checked.</summary>
    public virtual string? RefusePassage(DungeonMove move) => null;

    /// <summary>Lock: the way is open; room mechanisms and the prepared cell have not been checked.</summary>
    public virtual string? RefuseArrival(DungeonMove move) => null;
}

/// <summary>Chooses the move rule of a run's kind.</summary>
internal sealed class DungeonMoveRuleService(ISealedTreasureRuleService sealedTreasure)
{
    private static readonly DungeonMoveRule Ordinary = new OrdinaryRule();
    private static readonly DungeonMoveRule LostLand = new LostLandRule();
    private static readonly DungeonMoveRule YundyRun = new YundyRunRule();
    private static readonly DungeonMoveRule GothicParty = new GothicPartyRule();
    private static readonly DungeonMoveRule RoundTable = new RoundTableRule();
    private static readonly DungeonMoveRule ThreeKingdoms = new ThreeKingdomsRule();
    private static readonly DungeonMoveRule Battleship = new BattleshipRule();
    private static readonly DungeonMoveRule Kronos = new KronosRule();
    private readonly DungeonMoveRule sealedTreasureRule = new SealedTreasureRule(sealedTreasure);

    public DungeonMoveRule RuleFor(DungeonRunMode mode) => mode.Kind switch
    {
        DungeonRunKind.Ordinary or DungeonRunKind.Dimension or DungeonRunKind.Hell or DungeonRunKind.Mirror
            or DungeonRunKind.Sao or DungeonRunKind.Despair or DungeonRunKind.Tournament or DungeonRunKind.Altar
            or DungeonRunKind.Guardian or DungeonRunKind.GiantDragon or DungeonRunKind.SouthernDale
            or DungeonRunKind.TauKingdom or DungeonRunKind.GoldSilverHorn or DungeonRunKind.Couple
            or DungeonRunKind.DarkElfRuins or DungeonRunKind.AntonRaid or DungeonRunKind.GuildDungeon
            or DungeonRunKind.AncientGate or DungeonRunKind.Beanstalk or DungeonRunKind.HalloweenTrain
            or DungeonRunKind.TerraRace or DungeonRunKind.AdventurerVacation or DungeonRunKind.EpicRoad
            or DungeonRunKind.TreasureCity or DungeonRunKind.AntonConquest => Ordinary,
        DungeonRunKind.LostLand => LostLand,
        DungeonRunKind.YundyRun => YundyRun,
        DungeonRunKind.MoroLaboratory => new MoroLaboratoryRule((DungeonRunMode.MoroLaboratory)mode),
        // Only the trial carries a plan; the kind's other dungeon walks through ordinary doors.
        DungeonRunKind.Heras => mode is DungeonRunMode.HerasTrial(var trial) ? new HerasTrialRule(trial) : Ordinary,
        DungeonRunKind.GothicParty => GothicParty,
        DungeonRunKind.SeaChase => new SeaChaseRule(((DungeonRunMode.SeaChase)mode).Plan),
        DungeonRunKind.SealedTreasure => sealedTreasureRule,
        DungeonRunKind.RoundTable => RoundTable,
        DungeonRunKind.ThreeKingdoms => ThreeKingdoms,
        DungeonRunKind.BattleshipGracia => Battleship,
        DungeonRunKind.Kronos => Kronos,
    };

    private class OrdinaryRule : DungeonMoveRule
    {
        public override DungeonMoveRoute Route(DungeonMove move) =>
            move.Cause == DungeonMoveCause.Door && move.Run.Layout.IsHiddenBossWarp(move.Run.CurrentCell, move.Target)
                ? new(move.Target, DungeonPassage.Link) : base.Route(move);

        public override bool RefusesPreparation(DungeonMove move) =>
            move.Run.Layout.IsHiddenBossWarp(move.Run.CurrentCell, move.Target) && RefusePassage(move) is not null;

        public override string? RefusePassage(DungeonMove move)
        {
            var run = move.Run;
            if (!run.Layout.IsHiddenBossWarp(run.CurrentCell, move.Target)) return null;
            if (run.IsCleared || run.ClearedAt is not null || run.VisitedCells.Contains(move.Target)
                || !run.ReadyParticipants.Contains(run.Participant!.CharacterId))
                return run.Layout.Mode is DungeonRunMode.SeaChase ? "SeaChaseHiddenBossWarp" : "HiddenBossWarp";
            return null;
        }
    }

    private sealed class YundyRunRule : DungeonMoveRule
    {
        public override string? RefuseDeparture(DungeonMove move) => "YundyRunSingleTrack";
    }

    private sealed class LostLandRule : DungeonMoveRule
    {
        public override DungeonMoveRoute Route(DungeonMove move) => move.Cause switch
        {
            DungeonMoveCause.Door => new(move.Target, DungeonPassage.Link),
            DungeonMoveCause.LostLandItem => new(move.Target, DungeonPassage.Carried),
            DungeonMoveCause.SeaChaseResult => base.Route(move),
        };

        public override string? RefuseDeparture(DungeonMove move) =>
            move.Run.ModeState is DungeonRunModeState.LostLand { Exploration: { } exploration } && exploration.HasExpired(move.At)
                ? "LostLandEnded" : null;

        public override string? RefuseArrival(DungeonMove move) =>
            move.Cause == DungeonMoveCause.LostLandItem
                && (!move.Run.Layout.Cells.TryGetValue(move.Target, out var room) || room.MapCandidates.Count == 0)
                ? "InvalidLostLandDestination" : null;
    }

    private sealed class MoroLaboratoryRule(DungeonRunMode.MoroLaboratory laboratory) : DungeonMoveRule
    {
        public override string? RefuseDeparture(DungeonMove move) =>
            move.Run.CurrentRoomMapId == laboratory.DefenseMapId || !move.Run.IsCleared ? "LaboratoryRoomLocked" : null;
    }

    private sealed class HerasTrialRule(HerasTrialPlan plan) : DungeonMoveRule
    {
        public override DungeonMoveRoute Route(DungeonMove move)
        {
            if (move.Cause != DungeonMoveCause.Door) return base.Route(move);
            var (run, requested, _, at) = move;
            if (plan.ResolveMove(run, requested) is not { } destination)
                return DungeonMoveRoute.Refused(requested, "HerasTrialGate");
            return new(destination, run.Layout.CanTraverse(run.CurrentCell, destination) ? DungeonPassage.Link : DungeonPassage.Carried)
            {
                NextModeState = run.ModeState is DungeonRunModeState.HerasTrial { Pending: { } pending } state
                    ? state with
                    {
                        Pending = null,
                        UsedGates = state.UsedGates.Add(run.CurrentCell),
                        ExperienceBonusPercent = pending.Gate.ExperienceBonusPercent,
                        BuffExpiresAt = at + plan.BuffDuration,
                    }
                    : null,
            };
        }
    }

    private sealed class GothicPartyRule : DungeonMoveRule
    {
        public override string? RefusePassage(DungeonMove move) =>
            GothicPartyRuleService.AllowsNextRoom(move.Run.Layout, move.Run.CurrentCell, move.Target, move.Run.IsCleared)
                ? null : "GothicPartyNextRoomNotReady";
    }

    private sealed class SeaChaseRule(SeaChasePlan plan) : OrdinaryRule
    {
        public override DungeonMoveRoute Route(DungeonMove move)
        {
            return move.Cause switch
            {
                DungeonMoveCause.Door => base.Route(move),
                DungeonMoveCause.SeaChaseResult => new(move.Target, DungeonPassage.Link)
                {
                    NextModeState = new DungeonRunModeState.SeaChase(move.Target == plan.SuccessCell),
                    RevivesParty = plan.ReviveOnLanding,
                },
                DungeonMoveCause.LostLandItem => base.Route(move),
            };
        }

        // A cell the maze does not join is reported as disconnected rather than as a chase refusal.
        public override bool RefusesPreparation(DungeonMove move) =>
            move.Run.Layout.CanTraverse(move.Run.CurrentCell, move.Target) && RefusePassage(move) is not null;

        public override string? RefusePassage(DungeonMove move)
        {
            var (run, _, cause, _) = move;
            var ready = run.ReadyParticipants.Contains(run.Participant!.CharacterId);
            // A21 can request the near room before reporting either outcome.
            if (run.Layout.IsSeaChaseOpening(run.CurrentCell))
                return cause != DungeonMoveCause.SeaChaseResult || run.ModeState is not null || !ready ? "SeaChaseOpening" : null;
            if (cause == DungeonMoveCause.SeaChaseResult)
                return "OutsideSeaChaseOpening";
            // A21 seaChaseBossRoom (39722) warps (7,0)->(0,1) while the single boss is still alive when APC 6402 survives.
            return base.RefusePassage(move);
        }
    }

    private sealed class SealedTreasureRule(ISealedTreasureRuleService rules) : DungeonMoveRule
    {
        public override string? RefuseArrival(DungeonMove move) =>
            rules.AllowsTraversal(move.Run.Layout.DungeonId, KilledCodes(move.Run), move.Run.CurrentCell, move.Target)
                ? null : "SealedTreasureGate";
    }

    private sealed class RoundTableRule : DungeonMoveRule
    {
        public override string? RefuseArrival(DungeonMove move) =>
            RoundTableDungeonRuleService.AllowsTraversal(move.Run.Layout, KilledCodes(move.Run), move.Target)
                ? null : "CamlannGatekeepersAlive";
    }

    private sealed class ThreeKingdomsRule : DungeonMoveRule
    {
        public override string? RefuseArrival(DungeonMove move) =>
            ThreeKingdomsDungeonRuleService.AllowsTraversal(move.Run.Layout, KilledCodes(move.Run), move.Target)
                ? null : "ThreeKingdomsBossGate";
    }

    /// <remarks>Asked in preparation alone: kills are never taken back, so the answer cannot change before the commit.</remarks>
    private sealed class BattleshipRule : DungeonMoveRule
    {
        public override bool RefusesPreparation(DungeonMove move) =>
            !BattleshipGraciaRuleService.AllowsRoomEntry(move.Run, move.Target);
    }

    /// <remarks>Asked in preparation alone; the lock does not look at it again.</remarks>
    private sealed class KronosRule : DungeonMoveRule
    {
        public override bool RefusesPreparation(DungeonMove move) => !move.Run.IsCleared;
    }

    private static IEnumerable<int> KilledCodes(DungeonRunState run) => run.Kills.Select(kill => kill.MonsterCode);
}
