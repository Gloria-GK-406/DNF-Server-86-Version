using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.World;
using Dfo.Server.Data.World;

namespace Dfo.Server.Protocol.Game.MonsterDeath;

internal sealed record ScanSeizeMoneyCommand : ICommand<IReadOnlyList<SeizeMoneyDeadline>>;
internal sealed record ExpireSeizeMoneyCommand(SeizeMoneyDeadline Deadline) : ICommand<bool>;

internal sealed class SeizeMoneyDeadlineHandler(ISeizeMoneyDomainService grace, IDungeonRunQueryDomainService runs,
    ISelectedSessionDomainService sessions, IOnlineUserQueryDomainService users,
    ICommandWorkUnits units, IDungeonClearDomainService clears, ICreatureRuntimeDomainService creatures,
    IQuestQueryDomainService quests, IGameCommandOutbox outbox)
    : ICommandHandler<ScanSeizeMoneyCommand, IReadOnlyList<SeizeMoneyDeadline>>,
        ICommandHandler<ExpireSeizeMoneyCommand, bool>
{
    public ValueTask<IReadOnlyList<SeizeMoneyDeadline>> HandleAsync(CommandExecutionContext context,
        ScanSeizeMoneyCommand command, CancellationToken ct) => ValueTask.FromResult(grace.Pending());

    public async ValueTask<bool> HandleAsync(CommandExecutionContext context, ExpireSeizeMoneyCommand command,
        CancellationToken ct)
    {
        var deadline = command.Deadline;
        var run = runs.Find(deadline.RunId);
        if (run is null || run.RoomVersion != deadline.RoomVersion || run.ClearOpen) return false;
        var recipients = run.Participants.Select(member => sessions.TryGetInWorld(member.CharacterId, out var session)
            && session.AccountId == member.AccountId && runs.Find(member.CharacterId)?.RunId == run.RunId ? session : null)
            .OfType<SelectedSessionIdentity>().ToArray();
        if (recipients.Length == 0) return false;
        var remaining = await units.WriteAsync(context, new("seize-money.expire", TimerRecipientCapture.Capture(recipients, users)),
            (_, token) => grace.ExpireAsync(deadline, token), ct).ConfigureAwait(false);
        if (remaining.Count == 0) return false;
        var reporter = recipients[0];
        var clear = await clears.TryOpenClearAsync(reporter.AccountId, reporter.CharacterId,
            run.RunId, run.RoomVersion, ct).ConfigureAwait(false);
        foreach (var session in recipients)
        {
            if (run.Layout.ConsumesFatigue)
                creatures.QueueRoomExperience(session, run.RunId, run.CurrentCell, 1);
            foreach (var actor in remaining)
                await outbox.RegisterSessionNotiAsync(session, MonsterDeathNotification.Empty(actor), ct).ConfigureAwait(false);
        }
        if (clear is not null)
            await DungeonClearCommandProjection.DeliverAsync(sessions, runs, recipients, quests, outbox,
                reporter, clear, ct).ConfigureAwait(false);
        return true;
    }
}

internal sealed class SeizeMoneyDeadlineSource(TimeProvider clock) : DungeonDeadlineSource
{
    public override DungeonDeadlineKind Kind => DungeonDeadlineKind.SeizeMoney;

    public override async ValueTask<DateTimeOffset?> RunAsync(DungeonDeadlineRound round, CancellationToken ct)
    {
        var pending = await round.SubmitAsync(new ScanSeizeMoneyCommand(), ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        foreach (var deadline in pending.Where(item => item.At <= now))
            await round.ItemAsync(new ExpireSeizeMoneyCommand(deadline), "expire", ct).ConfigureAwait(false);
        var next = (await round.SubmitAsync(new ScanSeizeMoneyCommand(), ct).ConfigureAwait(false))
            .Select(item => (DateTimeOffset?)item.At).Min();
        return next <= now ? now.AddMilliseconds(100) : next;
    }
}
