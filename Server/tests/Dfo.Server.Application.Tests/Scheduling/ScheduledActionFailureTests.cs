using System.Collections.Concurrent;
using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.PrivateStore;
using Dfo.Server.Abstractions.Scheduling;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Auction;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.DomainEvents;
using Dfo.Server.Application.Events;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.PrivateStore;
using Dfo.Server.Application.Scheduling;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Tests.Scheduling;

/// <summary>
/// How the scheduled tasks that isolate their actions tell one action's failure from one that ends the run,
/// through the real command bus, work units and transactions.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ScheduledActionFailureTests
{
    private const string NameTag = "character.name-tag.expiration";
    private const string Cleanup = "inventory.expiration.online";
    private const string Refill = "test.ticket-refill.online";
    private const string Lifecycle = "managed-event.reconciliation";
    private const string Auction = "auction.expiry";
    private const string Store = "private-store.return";

    /// <summary>Each task, what its report says, and how many units one run of this fixture opens.</summary>
    private static readonly Dictionary<string, (string Message, int Units, bool PerSession, string? Warning)> Tasks = new()
    {
        [NameTag] = ("Online name tag expiration failed for some characters.", 3, true, null),
        [Cleanup] = ("Online expired-item cleanup had failed characters.", 3, true, "Online expired-item cleanup failed"),
        [Refill] = ($"Online ticket refill {Refill} failed.", 3, true, "Online ticket refill"),
        [Lifecycle] = ("Managed event reconciliation failed for some events.", 3, false, null),
        [Auction] = ("Auction expiry failed for some listings.", 3, false, null),
        [Store] = ("Private store return failed.", 1, false, null),
    };

    public static TheoryData<string, string> Isolated => Cross(Tasks.Keys, ["action", "commit", "aborted"]);
    public static TheoryData<string, string> Escaping => Cross(Tasks.Keys, ["cancelled", "uncertain", "uncertain-nested", "uncertain-commit", "uncertain-abort"]);
    public static TheoryData<string, string> EscapingCleanup => Cross(Tasks.Keys, ["cleanup", "cleanup-nested"]);
    public static TheoryData<string> SessionTasks => [.. Tasks.Where(x => x.Value.PerSession).Select(x => x.Key)];

    [Theory]
    [MemberData(nameof(Isolated))]
    public async Task A_failed_action_or_known_commit_rollback_costs_only_its_own_unit_and_reports_its_own_cause(string task, string mode)
    {
        await using var world = new World(task, mode);
        var error = await Assert.ThrowsAsync<AggregateException>(() => world.RunAsync());

        var (message, units, _, warning) = Tasks[task];
        Assert.StartsWith(message, error.Message);
        Assert.Same(world.Cause, Assert.Single(error.InnerExceptions));
        Assert.Equal(Enumerable.Range(1, units), world.Attempts);
        Assert.Equal([1], world.RolledBack);
        Assert.Equal(Enumerable.Range(2, units - 1), world.Committed);
        Assert.Empty(world.Fenced);
        Assert.Equal(warning is null ? 0 : 1, world.Warnings.Count(x => warning is not null && x.StartsWith(warning, StringComparison.Ordinal)));

        world.Mode = "healthy";
        await world.RunAsync();
        Assert.Equal(units * 2, world.Attempts.Count);
    }

    [Theory]
    [MemberData(nameof(Escaping))]
    [MemberData(nameof(EscapingCleanup))]
    public async Task Cancellation_an_unknown_outcome_or_a_failed_event_scope_ends_the_run_at_that_action(string task, string mode)
    {
        await using var world = new World(task, mode);
        var error = await Record.ExceptionAsync(() => world.RunAsync());

        Assert.NotNull(error);
        Assert.Equal([1], world.Attempts);
        Assert.Empty(world.Committed);
        Assert.Empty(world.Warnings);
        Assert.False(error.Message.StartsWith(Tasks[task].Message, StringComparison.Ordinal), "The run reported an isolated failure.");
        // The auction reads its due listings in a unit of its own, so what fails after it fails after a commit.
        var afterCommit = task == Auction;
        var uncertain = mode.StartsWith("uncertain", StringComparison.Ordinal);
        if (mode == "cancelled" && !afterCommit) Assert.Same(world.Cause, error);
        else Assert.True(GameplayJob.EndedAJob(error));
        Assert.Equal(mode.StartsWith("cleanup", StringComparison.Ordinal), DomainEventScopeCleanupException.Contains(error));
        Assert.Equal(uncertain || afterCommit, TransactionOutcomeUncertainException.Contains(error));
        Assert.Equal(uncertain && Tasks[task].PerSession ? [World.Session(1)] : [], world.Fenced);
    }

    [Theory]
    [MemberData(nameof(SessionTasks))]
    public async Task A_character_that_leaves_during_its_own_failed_action_is_not_reported_and_the_rest_still_run(string task)
    {
        await using var world = new World(task, "action") { LeavesDuringAction = true };
        await world.RunAsync();
        Assert.Equal([1, 2, 3], world.Attempts);
        Assert.Equal([1], world.RolledBack);
        Assert.Equal([2, 3], world.Committed);
        Assert.Empty(world.Warnings);

        await world.RunAsync();
        Assert.Equal([1, 2, 3, 2, 3], world.Attempts);
    }

    private static TheoryData<string, string> Cross(IEnumerable<string> tasks, string[] modes)
    {
        var data = new TheoryData<string, string>();
        foreach (var task in tasks)
            foreach (var mode in modes) data.Add(task, mode);
        return data;
    }

    /// <summary>One task over three characters, events or listings; the first one's action follows <see cref="Mode"/>.</summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly ServiceProvider provider;
        private readonly CancellationTokenSource stopping = new();
        private readonly HashSet<SelectedSessionIdentity> inWorld = [Session(1), Session(2), Session(3)];
        private readonly string task;

        public World(string task, string mode)
        {
            this.task = task;
            Mode = mode;
            Cause = mode switch
            {
                "cancelled" => new OperationCanceledException("the action observed the stop request"),
                "uncertain" => Uncertain(),
                "uncertain-nested" => new InvalidOperationException("wrapped", Uncertain()),
                "cleanup" => new DomainEventScopeCleanupException(new IOException("scope disposal")),
                "cleanup-nested" => new AggregateException(new IOException("action"),
                    new InvalidOperationException("wrapped", new DomainEventScopeCleanupException(new IOException("scope disposal")))),
                _ => new IOException("the action's own failure"),
            };
            var services = new ServiceCollection().AddLogging(logging => logging.AddProvider(new WarningLog(this)));
            services.AddCommandDispatching();
            services.AddSessionSafetyStandIns();
            var sessions = TestRequired.Absent<ISelectedSessionDomainService>((method, args) => method.Name switch
            {
                nameof(ISelectedSessionDomainService.StandingOf) => inWorld.Contains((SelectedSessionIdentity)args![0]!) || LeavesDuringAction
                    ? new SelectedSessionStanding(SelectedSessionPhase.InWorld, false, false) : null,
                nameof(ISelectedSessionDomainService.IsInWorld) => inWorld.Contains((SelectedSessionIdentity)args![0]!),
                nameof(ISelectedSessionDomainService.Fence) => Fence((SelectedSessionIdentity)args![0]!),
                _ => null,
            });
            services.AddSingleton(sessions);
            services.AddSingleton(TestRequired.Absent<ISelectedSessionSnapshotQuery>((_, _) =>
                (IReadOnlyList<SelectedSessionIdentity>)[Session(1), Session(2), Session(3)]));
            services.AddSingleton(TestRequired.Absent<IOnlineUserQueryDomainService>((method, _) =>
                method.Name == nameof(IOnlineUserQueryDomainService.TryGetByConnection) ? false : null));
            switch (task)
            {
                case NameTag:
                    Register<CharacterNameTagExpirationJob>(services);
                    services.AddSingleton(TestRequired.Absent<ICharacterNameTagDomainService>((_, args) => ActAsync(args, true)));
                    break;
                case Cleanup:
                    Register<OnlineExpiredItemCleanupJob>(services);
                    services.AddSingleton(TestRequired.Absent<IOnlineExpiredItemCleanupDomainService>((_, args) => ActAsync(args, true)));
                    break;
                case Refill:
                    Register<OnlineTicketRefillJob<IOnlineTicketRefillDomainService>>(services);
                    services.AddSingleton(TestRequired.Absent<IOnlineTicketRefillDomainService>((_, args) => ActAsync(args, true)));
                    break;
                case Lifecycle:
                    Register<ManagedEventLifecycleTask>(services);
                    services.AddSingleton(TestRequired.Absent<IManagedEventLifecycleDomainService>((method, args) =>
                        method.Name == nameof(IManagedEventLifecycleDomainService.ReconcileAsync)
                            ? ActAsync(args, true) : (IReadOnlyList<int>)[1, 2, 3]));
                    break;
                case Auction:
                    Register<AuctionExpiryTask>(services);
                    services.AddSingleton(TestRequired.Absent<IAuctionHouseDomainService>((method, args) =>
                        method.Name == nameof(IAuctionHouseDomainService.SettleExpiredAsync)
                            ? ActAsync(args, true) : ValueTask.FromResult<IReadOnlyList<AuctionListingId>>([new(1), new(2), new(3)])));
                    break;
                case Store:
                    Register<PrivateStoreReturnTask>(services);
                    services.AddSingleton(TestRequired.Absent<IPrivateStoreDomainService>((_, args) => ActAsync(args, 1)));
                    break;
            }
            provider = services.BuildServiceProvider();
        }

        public string Mode { get; set; }
        public Exception Cause { get; }
        public bool LeavesDuringAction { get; init; }
        public List<int> Attempts { get; } = [];
        public List<int> Committed { get; } = [];
        public List<int> RolledBack { get; } = [];
        public List<SelectedSessionIdentity> Fenced { get; } = [];
        public ConcurrentQueue<string> Warnings { get; } = [];

        public static SelectedSessionIdentity Session(int character) =>
            new(new(character), new(character), new($"scheduled-{character}"), 1, (ushort)character, 10011);

        public Task RunAsync() => TestScheduledTasks.RunActualAsync(provider, task, stopping.Token).AsTask();

        public async ValueTask DisposeAsync()
        {
            await provider.DisposeAsync();
            stopping.Dispose();
        }

        private void Register<TTask>(IServiceCollection services) where TTask : class, IScheduledGameplayTask
        {
            services.AddScoped<TTask>();
            services.AddScheduledTask(new(task, new IntervalTaskSchedule(TimeSpan.FromMinutes(1)), typeof(TTask)));
        }

        /// <summary>The domain call of one unit, which wrote something before its outcome was decided.</summary>
        private async ValueTask<T> ActAsync<T>(object?[]? args, T result)
        {
            var item = args![0] switch
            {
                SelectedSessionIdentity session => session.CharacterId.Value,
                AuctionListingId listing => (int)listing.Value,
                int id when task == Lifecycle => id,
                _ => 1,
            };
            await Task.Yield();
            Attempts.Add(item);
            var transaction = provider.GetRequiredService<IDomainTransactionAccessor>().Current!;
            var mode = item == 1 ? Mode : "healthy";
            // Before the write, so a commit broken here leaves the write unsettled.
            if (mode == "commit") transaction.Enlist(Cause, () => new RefusedCommit(Cause));
            if (mode == "uncertain-commit") transaction.Enlist(Cause, () => new BrokenCommit(Cause));
            transaction.Enlist(this, () => new Write(this, item));
            if (mode is "healthy" or "commit" or "uncertain-commit") return result;
            if (mode == "cancelled") await stopping.CancelAsync();
            if (LeavesDuringAction) inWorld.Remove(Session(1));
            // As the mailbox does: the callee rolls the unit back itself before it reports the failure.
            if (mode == "uncertain-abort") transaction.Enlist(Cause, () => new BrokenRollback());
            if (mode is "aborted" or "uncertain-abort") await ((DomainTransaction)transaction).AbortActionAsync(Cause);
            throw Cause;
        }

        private object Fence(SelectedSessionIdentity session)
        {
            Fenced.Add(session);
            return true;
        }

        private static TransactionOutcomeUncertainException Uncertain() =>
            new(TransactionUncertaintyReason.RollbackFailure, "outcome unknown", new IOException("rollback"));

        /// <summary>What the unit changed.</summary>
        private sealed class Write(World world, int item) : ITransactionParticipant
        {
            public bool CommitCanFail => false;
            public ValueTask PrepareAsync(CancellationToken ct) => ValueTask.CompletedTask;
            public ValueTask CommitAsync(CancellationToken ct) { world.Committed.Add(item); return ValueTask.CompletedTask; }
            public ValueTask RollbackAsync(CancellationToken ct) { world.RolledBack.Add(item); return ValueTask.CompletedTask; }
        }

        /// <summary>A store whose commit is refused with nothing applied.</summary>
        private sealed class RefusedCommit(Exception cause) : ITransactionParticipant, ITransactionFailureSource
        {
            public TransactionFailureFact? LastFailure { get; private set; }
            public bool CommitCanFail => true;
            public ValueTask PrepareAsync(CancellationToken ct) => ValueTask.CompletedTask;
            public ValueTask CommitAsync(CancellationToken ct)
            {
                LastFailure = new(this, cause, TransactionFailurePhase.FallibleCommit, TransactionFailureKind.KnownStorage);
                return ValueTask.FromException(cause);
            }
            public ValueTask RollbackAsync(CancellationToken ct) => ValueTask.CompletedTask;
        }

        /// <summary>A participant that cannot confirm its rollback.</summary>
        private sealed class BrokenRollback : ITransactionParticipant
        {
            public bool CommitCanFail => false;
            public ValueTask PrepareAsync(CancellationToken ct) => ValueTask.CompletedTask;
            public ValueTask CommitAsync(CancellationToken ct) => ValueTask.CompletedTask;
            public ValueTask RollbackAsync(CancellationToken ct) => ValueTask.FromException(new IOException("rollback"));
        }

        /// <summary>A participant that fails the commit it declared could not fail, leaving the outcome unknown.</summary>
        private sealed class BrokenCommit(Exception cause) : ITransactionParticipant
        {
            public bool CommitCanFail => false;
            public ValueTask PrepareAsync(CancellationToken ct) => ValueTask.CompletedTask;
            public ValueTask CommitAsync(CancellationToken ct) => ValueTask.FromException(cause);
            public ValueTask RollbackAsync(CancellationToken ct) => ValueTask.CompletedTask;
        }
    }

    /// <summary>The warnings the task under test logged itself.</summary>
    private sealed class WarningLog(World world) : ILoggerProvider, ILogger
    {
        private bool recorded;
        public ILogger CreateLogger(string category) => new WarningLog(world)
        {
            recorded = category.Contains(nameof(OnlineExpiredItemCleanupJob), StringComparison.Ordinal)
                || category.Contains("OnlineTicketRefillJob", StringComparison.Ordinal),
        };
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => recorded && level == LogLevel.Warning;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
        {
            if (IsEnabled(level)) world.Warnings.Enqueue(format(state, error));
        }
    }
}
