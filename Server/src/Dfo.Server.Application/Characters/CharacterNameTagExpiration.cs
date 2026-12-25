using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Scheduling;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.DomainEvents;
using Dfo.Server.Application.Scheduling;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.World;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dfo.Server.Application.Characters;

internal sealed class CharacterNameTagExpirationJob(ISelectedSessionSnapshotQuery online, ISelectedSessionDomainService sessions, IOnlineUserQueryDomainService users,
    ICharacterNameTagDomainService tags, ICommandWorkUnits units) : IScheduledGameplayTask
{
    public async ValueTask<ScheduledTaskBusinessResult> RunAsync(CommandExecutionContext execution, ScheduledTaskContext scheduled, CancellationToken ct)
    {
        var failures = new List<Exception>();
        foreach (var session in online.Snapshot())
        {
            if (!sessions.IsInWorld(session)) continue;
            var error = await units.AttemptAsync(execution, new("character.name-tag.expiration", [ScheduledSessionRecipient.Capture(session, users)]),
                token => tags.ExpireAsync(session, token), ct).ConfigureAwait(false);
            if (error is not null && sessions.IsInWorld(session))
            {
                failures.Add(error);
            }
        }
        return ScheduledTaskBusinessResult.Handled(execution, "Online name tag expiration failed for some characters.", failures);
    }
}

internal static class CharacterNameTagRegistration
{
    internal static void AddCharacterNameTags(this IServiceCollection services)
    {
        services.TryAddSingleton<ICharacterNameTagRuleService, CharacterNameTagRuleService>();
        services.TryAddSingleton<ICharacterNameTagDomainService, CharacterNameTagDomainService>();
        services.AddDomainEvent<CharacterNameTagExpired>("character.name-tag-expired", 1);
        services.AddScoped<CharacterNameTagExpirationJob>();
        services.AddScheduledTaskFactory(sp => new("character.name-tag.expiration", new IntervalTaskSchedule(TimeSpan.FromMinutes(1)), typeof(CharacterNameTagExpirationJob)));

    }
}
