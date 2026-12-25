using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Scheduling;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Scheduling;

namespace Dfo.Server.Application.Events;

public sealed record InitializeManagedEventsCommand : ICommand<bool>;

internal sealed class InitializeManagedEventsCommandHandler(IManagedEventLifecycleDomainService lifecycle,
    ICommandWorkUnits units, TimeProvider clock) : ICommandHandler<InitializeManagedEventsCommand, bool>
{
    public async ValueTask<bool> HandleAsync(CommandExecutionContext context, InitializeManagedEventsCommand command, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        foreach (var id in lifecycle.EventIds)
            await units.WriteAsync(context, new("managed-event.startup-reconciliation", []),
                (_, token) => lifecycle.ReconcileAsync(id, now, token, notifyClients: false), ct).ConfigureAwait(false);
        return true;
    }
}

internal sealed class ManagedEventLifecycleTask(IManagedEventLifecycleDomainService lifecycle,
    ICommandWorkUnits units, TimeProvider clock) : IScheduledGameplayTask
{
    public async ValueTask<ScheduledTaskBusinessResult> RunAsync(CommandExecutionContext execution, ScheduledTaskContext scheduled, CancellationToken ct)
    {
        var failures = new List<Exception>();
        var now = clock.GetUtcNow();
        foreach (var id in lifecycle.EventIds)
        {
            var failure = await units.AttemptAsync(execution, new("managed-event.scheduled-reconciliation", []),
                token => lifecycle.ReconcileAsync(id, now, token), ct).ConfigureAwait(false);
            if (failure is not null) failures.Add(failure);
        }
        return ScheduledTaskBusinessResult.Handled(execution, "Managed event reconciliation failed for some events.", failures);
    }
}
