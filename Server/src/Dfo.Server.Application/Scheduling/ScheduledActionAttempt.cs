using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.DomainEvents;

namespace Dfo.Server.Application.Scheduling;

/// <summary>One action of a scheduled task that may fail without failing the run.</summary>
/// <remarks>
/// Only whether the failure is confined to the unit is decided here. What one action covers, who receives it,
/// and whether its failure is still worth reporting belong to the task.
/// </remarks>
internal static class ScheduledActionAttempt
{
    /// <summary>
    /// Runs the action in its own write unit and returns the failure that rolled back that unit alone, or null.
    /// Cancellation, an unknown transaction outcome and an event scope that could not be released are thrown:
    /// the run cannot safely go on to its next action after any of them.
    /// </summary>
    internal static async ValueTask<Exception?> AttemptAsync<TResult>(this ICommandWorkUnits units, CommandExecutionContext execution,
        CommandWorkUnitDeclaration declaration, Func<CancellationToken, ValueTask<TResult>> action, CancellationToken ct)
    {
        Exception? actionFailure = null;
        var result = await units.WriteResultAsync(execution, declaration, async (unit, token) =>
        {
            try
            {
                await action(token).ConfigureAwait(false);
                return true;
            }
            catch (Exception error) when (error is not OperationCanceledException
                && !TransactionOutcomeUncertainException.Contains(error) && !DomainEventScopeCleanupException.Contains(error))
            {
                execution.DemandRequest();
                unit.RequireRollback(error);
                actionFailure = error;
                return false;
            }
        }, ct).ConfigureAwait(false);
        return result is CommandWriteResult<bool>.CommitRolledBack rolledBack ? rolledBack.Cause : actionFailure;
    }
}
