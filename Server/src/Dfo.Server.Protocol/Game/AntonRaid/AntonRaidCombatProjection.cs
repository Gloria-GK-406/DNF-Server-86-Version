using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.AntonRaid;

internal sealed class AntonRaidCombatNotificationSubscriber(IEventService events, IAntonRaidDomainService raids,
    ISelectedSessionDomainService sessions, TimeProvider clock, ILogger<AntonRaidCombatNotificationSubscriber> logger)
    : IDomainEventSubscriber<AntonRaidCombatChanged>
{
    public async ValueTask HandleAsync(DomainEventEnvelope<AntonRaidCombatChanged> message, CancellationToken ct)
    {
        var change = message.Payload;
        var recipients = change.Audience.Select(character => sessions.TryGetInWorld(character, out var session) ? session : null)
            .OfType<SelectedSessionIdentity>()
            .Where(session => raids.IsInCombatPhase(session, change.Snapshot.Instance, change.Snapshot.Phase))
            .ToArray();
        if (recipients.Length == 0)
            return;
        if (AntonRaidCombatFrames.ShieldChanged(change))
            LogShield(change.Snapshot, null, recipients.Length);
        else if (change.ParticipationChanges.Count != 0 && change.Snapshot.Phase == 1)
            await SyncVolcanoArrivalsAsync(change, recipients, ct).ConfigureAwait(false);
        var notices = AntonRaidCombatFrames.Change(change, clock.GetUtcNow());
        if (notices.Count > 0)
            _ = await events.ProjectAsync(new NotificationAudience.TheseSessions(recipients),
                new AntonRaidRuntimeChanged(notices), ct).ConfigureAwait(false);
    }

    private async ValueTask SyncVolcanoArrivalsAsync(AntonRaidCombatChanged change,
        SelectedSessionIdentity[] recipients, CancellationToken ct)
    {
        foreach (var entry in change.ParticipationChanges)
        {
            if (entry.DungeonId != 219 || entry.Kind is not (AntonRaidParticipationKind.Ready or AntonRaidParticipationKind.AdditionalReady))
                continue;
            foreach (var session in recipients.Where(s => entry.Members.Contains(s.CharacterId)))
            {
                var sortie = change.Snapshot.Sorties.FirstOrDefault(s => s.DungeonId == 219 && s.Participants.Contains(session.CharacterId));
                if (sortie is null || raids.CombatSnapshot(session) is not { } current
                    || current.Instance != change.Snapshot.Instance || current.Phase != change.Snapshot.Phase
                    || !current.Sorties.Any(s => s.Run == sortie.Run && !s.Cleared && s.Participants.Contains(session.CharacterId)))
                    continue;
                _ = await events.ProjectAsync(new NotificationAudience.TheseSessions([session]),
                    new AntonRaidRuntimeChanged([AntonRaidCombatFrames.VolcanoShield(current)]), ct).ConfigureAwait(false);
                LogShield(current, sortie.Run, 1);
            }
        }
    }

    private void LogShield(AntonRaidCombatSnapshot snapshot, Guid? run, int recipients) =>
        logger.LogInformation("Anton volcano instance={Instance} phase={Phase} run={Run} reason={Reason} energy={Energy} open={Open} recipients={Recipients}",
            snapshot.Instance, snapshot.Phase, run, run.HasValue ? "ready" : snapshot.Symbols[111] == 1 ? "break" : "recover",
            snapshot.Symbols[110], snapshot.Symbols[111], recipients);
}

internal static class AntonRaidCombatFrames
{
    internal static bool ShieldChanged(AntonRaidCombatChanged change) =>
        change.Snapshot.Phase == 1 && change.Symbols.Any(symbol => symbol.Key == 111);

    internal static AntonRaidRuntimeNotice VolcanoShield(AntonRaidCombatSnapshot snapshot)
    {
        var open = snapshot.Symbols[111];
        return Symbols([new(open == 1 ? 127u : 126u, 0), new(110, snapshot.Symbols[110]),
            new(111, open), new(open == 1 ? 126u : 127u, 1)]);
    }

    internal static IReadOnlyList<IGameNotiMessage> Change(AntonRaidCombatChanged change, DateTimeOffset now)
    {
        var frames = new List<IGameNotiMessage>();
        foreach (var map in change.Maps)
            frames.Add(AntonRaidRuntimeNotice.Write(ServerMessageType.GameAntonRaidMapChanged, writer =>
            {
                writer.Write(checked((uint)map.Key));
                writer.Write((byte)0);
                writer.Write((byte)map.Value);
            }));
        if (change.InfectedMapChanged)
            frames.Add(MapSnapshot(change.Snapshot));
        // Only the barrier transition is a single ordered group. Preserve unrelated script pulses.
        var transition = ShieldChanged(change);
        var projected = false;
        foreach (var symbol in change.Symbols)
        {
            if (transition && symbol.Key is 110 or 111 or 126 or 127)
            {
                if (!projected)
                    frames.Add(VolcanoShield(change.Snapshot));
                projected = true;
            }
            else
                frames.Add(Symbols([symbol]));
        }
        foreach (var timer in change.Timers)
        {
            frames.Add(Timer(timer));
            if (timer.Kind == AntonRaidCombatDeadlineKind.Attack)
                frames.Add(Remaining(timer.At, now));
        }
        if (change.BuffsChanged)
            frames.Add(Buffs(change.Snapshot.Buffs));
        if (change.Participation)
        {
            if (change.ParticipationChanges.Count > 0)
                frames.Add(Participation(change.ParticipationChanges));
            frames.Add(Status(change.Snapshot));
        }
        if (change.LifeChange is { } life)
            frames.Add(AntonRaidRuntimeNotice.Write(ServerMessageType.GameAntonRaidMemberLife, writer =>
            {
                writer.Write(SelectedSessionIdentity.ToWireUserId(life.Character));
                writer.Write(life.State == AntonRaidLifeState.Revived ? (byte)1 : (byte)0);
            }));
        return frames;
    }

    internal static IReadOnlyList<IGameNotiMessage> Snapshot(AntonRaidCombatSnapshot snapshot, DateTimeOffset now,
        bool includeMovieSymbols = false)
    {
        var frames = new List<IGameNotiMessage> { MapSnapshot(snapshot), Symbols([new(0, 0)]) };
        // A21 object 15459 acts on KILL ALL CHARACTER again if a snapshot restores it after the reset.
        const uint killAllCharacter = 102;
        var symbols = snapshot.Symbols.Where(symbol => symbol.Key != killAllCharacter
            && (includeMovieSymbols || symbol.Key is < 121 or > 128)).ToArray();
        if (symbols.Length > 0)
            frames.Add(Symbols(symbols));
        frames.AddRange(snapshot.Timers.Select(Timer));
        if (snapshot.Timers.SingleOrDefault(timer => timer.Kind is AntonRaidCombatDeadlineKind.Attack
            or AntonRaidCombatDeadlineKind.Intermission) is { Duration: > 0 } wholePhase)
            frames.Add(Remaining(wholePhase.At, now, wholePhase.Kind == AntonRaidCombatDeadlineKind.Intermission ? (byte)1 : (byte)0));
        var participation = snapshot.Sorties.Where(sortie => sortie.Participants.Count > 0)
            .Select(sortie => new AntonRaidParticipationChange(sortie.DungeonId,
                sortie.Cleared ? AntonRaidParticipationKind.Cleared : AntonRaidParticipationKind.AdditionalReady, sortie.Participants))
            .ToArray();
        if (participation.Length > 0)
            frames.Add(Participation(participation, restoring: true));
        frames.Add(Buffs(snapshot.Buffs));
        frames.Add(Status(snapshot));
        return frames;
    }

    private static AntonRaidRuntimeNotice MapSnapshot(AntonRaidCombatSnapshot snapshot) =>
        AntonRaidRuntimeNotice.Write(ServerMessageType.GameAntonRaidMapSnapshot, writer =>
        {
            writer.Write((byte)0);
            writer.Write(checked((byte)snapshot.Maps.Count));
            foreach (var map in snapshot.Maps)
            {
                writer.Write(checked((uint)map.Key));
                writer.Write((byte)map.Value);
            }
            writer.Write(snapshot.InfectedMap);
        });

    private static AntonRaidRuntimeNotice Symbols(IReadOnlyList<KeyValuePair<uint, uint>> symbols) =>
        AntonRaidRuntimeNotice.Write(ServerMessageType.GameAntonRaidSymbols, writer =>
        {
            writer.Write(checked((byte)symbols.Count));
            foreach (var symbol in symbols)
            {
                writer.Write(symbol.Key);
                writer.Write(symbol.Value);
            }
        });

    private static AntonRaidRuntimeNotice Timer(AntonRaidCombatDeadline timer) =>
        AntonRaidRuntimeNotice.Write(ServerMessageType.GameAntonRaidSetTimer, writer =>
        {
            writer.Write(timer.TimerType);
            writer.Write(timer.Key);
            writer.Write(checked((uint)timer.At.ToUnixTimeSeconds()));
            writer.Write(checked((uint)timer.Duration));
        });

    private static AntonRaidRuntimeNotice Remaining(DateTimeOffset at, DateTimeOffset now, byte kind = 0) =>
        AntonRaidRuntimeNotice.Write(ServerMessageType.GameAntonRaidRemaining, writer =>
        {
            writer.Write(kind);
            writer.Write(checked((uint)Math.Max(0, Math.Ceiling((at - now).TotalSeconds))));
        });

    private static AntonRaidRuntimeNotice Buffs(IReadOnlyList<AntonRaidBuffGroup> groups) =>
        AntonRaidRuntimeNotice.Write(ServerMessageType.GameAntonRaidBuffStatus, writer =>
        {
            writer.Write(checked((byte)groups.Count));
            foreach (var buff in groups)
            {
                writer.Write(buff.Type);
                writer.Write(checked((byte)buff.Targets.Count));
                foreach (var target in buff.Targets)
                {
                    writer.Write(target.Squad is { } squad ? (ushort)squad : ushort.MaxValue);
                    writer.Write(SelectedSessionIdentity.ToWireUserId(target.Character));
                    writer.Write(checked((uint)target.ActiveUntil.ToUnixTimeSeconds()));
                    writer.Write(checked((uint)target.CooldownUntil.ToUnixTimeSeconds()));
                }
            }
        });

    private static AntonRaidRuntimeNotice Participation(IReadOnlyList<AntonRaidParticipationChange> changes,
        bool restoring = false)
    {
        var groups = new List<(int Dungeon, byte Operation, ushort[] Members)>();
        foreach (var change in changes)
        {
            var members = change.Members.Select(SelectedSessionIdentity.ToWireUserId).ToArray();
            if (restoring || change.Kind != AntonRaidParticipationKind.Cleared)
                groups.Add((change.DungeonId, 0, members));
            // A21 appends UIDs for both 1 and 2. Only 1 also emits entry text (DSTR 7D30).
            switch (change.Kind)
            {
                case AntonRaidParticipationKind.Ready:
                    groups.Add((change.DungeonId, 1, members));
                    break;
                case AntonRaidParticipationKind.AdditionalReady:
                    groups.Add((change.DungeonId, 2, members));
                    break;
                case AntonRaidParticipationKind.Cleared:
                    groups.Add((change.DungeonId, 4, members));
                    break;
            }
        }
        return AntonRaidRuntimeNotice.Write(ServerMessageType.GameAntonRaidParticipation, writer =>
        {
            writer.Write(checked((byte)groups.Count));
            foreach (var group in groups)
            {
                writer.Write(checked((uint)group.Dungeon));
                writer.Write(group.Operation);
                writer.Write(checked((byte)group.Members.Length));
                foreach (var member in group.Members) writer.Write(member);
            }
        });
    }

    // 027B describes the whole raid. 0249 alone describes who has loaded a dungeon.
    internal static AntonRaidRuntimeNotice Status(AntonRaidCombatSnapshot snapshot) =>
        AntonRaidRuntimeNotice.Write(ServerMessageType.GameAntonRaidMonsterStatus, writer =>
        {
            var groups = snapshot.Lineup
                .GroupBy(member => (member.Squad, Solo: member.Squad == 0 ? member.Character : default))
                .ToArray();
            writer.Write(checked((byte)groups.Length));
            foreach (var group in groups)
            {
                var sortie = snapshot.Sorties.FirstOrDefault(item => item.Squad == group.Key.Squad);
                writer.Write((ushort)group.Key.Squad);
                writer.Write(checked((byte)group.Count()));
                foreach (var member in group) writer.Write(SelectedSessionIdentity.ToWireUserId(member.Character));
                writer.Write(checked((uint)(sortie?.UsedCoins ?? 0)));
                writer.Write(checked((byte)(sortie?.MonsterHitPoints.Count ?? 0)));
                if (sortie is not null)
                    foreach (var hp in sortie.MonsterHitPoints) writer.Write(hp);
            }
        });
}
