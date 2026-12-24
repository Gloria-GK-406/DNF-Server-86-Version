using Dfo.Server.Abstractions.Channel;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Guilds;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Guilds;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.GuildInfo;
using Dfo.Server.Protocol.Game.GuildRoster;
using Dfo.Server.Protocol.Game.StateSynchronization;

namespace Dfo.Server.Protocol.Game.GuildApplications;

public sealed record GameGuildApplicationCommand(NetworkDispatchContext Dispatch, GuildApplicationRequest Request)
    : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Request;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Request.Metadata);
}

internal sealed class GameGuildApplicationCommandHandler(
    ISelectedSessionDomainService sessions,
    IGuildMembershipDomainService guilds,
    IGuildMembershipQueryDomainService query,
    IGuildDiscoveryDomainService discovery, IGuildOverviewDomainService overviews,
    IChannelEntryDomainService channels,
    ICharacterVisibleSessionDomainService visibility,
    ICommandWorkUnits units,
    IGameCommandOutbox outbox,
    ICommandProjections projections) : ICommandHandler<GameGuildApplicationCommand, bool>
{
    public async ValueTask<bool> HandleAsync(
        CommandExecutionContext context, GameGuildApplicationCommand command, CancellationToken ct)
    {
        var request = command.Request;
        var connection = command.Dispatch.Connection;
        if (!request.Valid || !sessions.TryGetInWorld(connection.ConnectionId, out var session))
        {
            IGameCmdMessage? refusal = request.MessageType switch
            {
                ClientMessageType.GameGuildApply => new GuildApplyReply(Error: request.Valid ? (byte)0x17 : (byte)0x9F),
                ClientMessageType.GameGuildApproveApplication => new GuildApproveReply(request.Id, false),
                ClientMessageType.GameGuildApplicationList => new GuildApplicationListReply(),
                _ => null,
            };
            if (refusal is not null)
                await outbox.RegisterCmdAsync(connection.ConnectionId, refusal, ct).ConfigureAwait(false);
            return false;
        }

        var actor = session.CharacterId;
        var recipient = new SelectedSessionRecipient(session, connection, request.Metadata);
        var declaration = new CommandWorkUnitDeclaration("guild-application", [recipient]);
        switch (request.MessageType)
        {
            case ClientMessageType.GameGuildApply:
                var applied = await units.WriteAsync(context, declaration, async (_, token) =>
                {
                    if (request.GuildName is not { } name || request.Message is not { } note)
                        return new ApplyResult(new GuildApplyReply(Error: 0x9F), null);
                    if (await discovery.FindGuildAsync(name, token).ConfigureAwait(false) is not { } target)
                        return new ApplyResult(new GuildApplyReply(Error: 0x15), null);
                    var result = await guilds.ApplyAsync(actor, target.Guild, note, token).ConfigureAwait(false);
                    if (result.Status != GuildMutationStatus.Success)
                        return new ApplyResult(new GuildApplyReply(Error: ApplyError(result.Status)), null);
                    var current = await query.FindPendingApplicationAsync(actor, token).ConfigureAwait(false);
                    var queue = await query.ReadApplicationQueueAsync(target.Guild, token).ConfigureAwait(false);
                    return new ApplyResult(new GuildApplyReply(current), queue);
                }, ct).ConfigureAwait(false);
                await outbox.RegisterCmdAsync(connection.ConnectionId, applied.Reply, ct).ConfigureAwait(false);
                if (applied.Queue is { Reviewers.Count: > 0 } submitted)
                {
                    await projections.ProjectAsync(new NotificationAudience.TheseCharacters(submitted.Reviewers),
                        new GuildApplicationQueueChanged(submitted.Entries, "收到一条新的公会入会申请。"), ct).ConfigureAwait(false);
                }
                return applied.Reply.Pending is not null;

            case ClientMessageType.GameGuildApplicationStatus:
                var pending = await units.ReadOnlyAsync(context, declaration, async token =>
                    new GuildApplicationStatusMessage(await query.FindPendingApplicationAsync(actor, token).ConfigureAwait(false)),
                    ct).ConfigureAwait(false);
                await outbox.RegisterNotiAsync(connection.ConnectionId, pending, ct).ConfigureAwait(false);
                return true;

            case ClientMessageType.GameGuildApplicationList:
                var listResult = await units.ReadOnlyAsync(context, declaration, async token =>
                {
                    var entries = await query.ReadApplicationEntriesAsync(actor, token).ConfigureAwait(false);
                    return new ListResult(entries is not null, entries ?? []);
                }, ct).ConfigureAwait(false);
                // A21 0113F040 only clears its process-wide application list vector when ok == 1.
                // Return an empty accepted list to non-reviewers so switching from a leader to a member
                // character on the same client does not keep stale rows in memory.
                await outbox.RegisterCmdAsync(connection.ConnectionId,
                    new GuildApplicationListReply(listResult.Entries), ct).ConfigureAwait(false);
                return listResult.Authorized;

            case ClientMessageType.GameGuildCancelApplication:
                var canceled = await units.WriteAsync(context, declaration, async (_, token) =>
                {
                    var guild = new GuildId(request.Id);
                    var result = await guilds.CancelApplicationAsync(actor, guild, token).ConfigureAwait(false);
                    if (result.Status != GuildMutationStatus.Success)
                        return new CancelResult(false, null);
                    return new CancelResult(true, await query.ReadApplicationQueueAsync(guild, token).ConfigureAwait(false));
                }, ct).ConfigureAwait(false);
                if (canceled.Queue is { Reviewers.Count: > 0 } updated)
                {
                    await projections.ProjectAsync(new NotificationAudience.TheseCharacters(updated.Reviewers),
                        new GuildApplicationQueueChanged(updated.Entries), ct).ConfigureAwait(false);
                }
                // A21 issues a separate status query as soon as it sends the cancellation.
                return canceled.Succeeded;

            case ClientMessageType.GameGuildApproveApplication:
            case ClientMessageType.GameGuildRejectApplication:
                return await ReviewAsync(context, request, connection, actor, declaration, ct).ConfigureAwait(false);

            default:
                throw new InvalidOperationException($"Unsupported guild application command {request.MessageType}.");
        }
    }

    private async ValueTask<bool> ReviewAsync(CommandExecutionContext context, GuildApplicationRequest request,
        NetworkConnectionContext requester, CharacterId actor, CommandWorkUnitDeclaration declaration, CancellationToken ct)
    {
        var connection = requester.ConnectionId;
        var approve = request.MessageType == ClientMessageType.GameGuildApproveApplication;
        if (request.Id is 0 or > int.MaxValue)
        {
            if (approve)
                await outbox.RegisterCmdAsync(connection, new GuildApproveReply(request.Id, false), ct).ConfigureAwait(false);
            return false;
        }

        var applicant = new CharacterId((int)request.Id);
        var reviewed = await units.WriteAsync(context, declaration, async (_, token) =>
        {
            var result = approve
                ? await guilds.ApproveAsync(actor, applicant, token).ConfigureAwait(false)
                : await guilds.RejectApplicationAsync(actor, applicant, token).ConfigureAwait(false);
            var accepted = result.Status == GuildMutationStatus.Success;
            var entries = await query.ReadApplicationEntriesAsync(actor, token).ConfigureAwait(false);
            var queue = accepted && result.Guild is { } targetGuild
                ? await query.ReadApplicationQueueAsync(targetGuild, token).ConfigureAwait(false)
                : null;
            if (!approve || !accepted)
                return new ReviewResult(accepted, ApproveError(result.Status), entries, queue, GuildInfoPanel.Empty, []);

            var panel = await GuildInfoPanel.ReadAsync(overviews, actor, token).ConfigureAwait(false);
            var roster = await query.ReadRosterEntriesAsync(actor, token).ConfigureAwait(false);
            return new ReviewResult(true, 0, entries, queue, panel, roster);
        }, ct).ConfigureAwait(false);

        if (approve)
            await outbox.RegisterCmdAsync(connection, new GuildApproveReply(request.Id, reviewed.Accepted, reviewed.Error), ct)
                .ConfigureAwait(false);
        if (reviewed.Entries is { } current)
            await outbox.RegisterCmdAsync(connection, new GuildApplicationListReply(current), ct).ConfigureAwait(false);
        if (!reviewed.Accepted)
            return false;

        if (reviewed.Queue is { } remaining)
        {
            var otherReviewers = remaining.Reviewers.Where(id => id != actor).ToArray();
            if (otherReviewers.Length > 0)
            {
                await projections.ProjectAsync(new NotificationAudience.TheseCharacters(otherReviewers),
                    new GuildApplicationQueueChanged(remaining.Entries), ct).ConfigureAwait(false);
            }
        }

        if (approve && sessions.TryGetInWorld(applicant, out var online))
        {
            // Refresh UserState before NOTI 0x007F so A21 0118EC60 sees the updated guild ID.
            await projections.ProjectAsync(new NotificationAudience.TheseSessions(visibility.Resolve(online)),
                new CharacterUserStateRefresh(online), ct).ConfigureAwait(false);
        }

        await projections.ProjectAsync(new NotificationAudience.TheseCharacters([applicant]),
            new GuildApplicationResolved(applicant, reviewed.Panel.FindMember(applicant)), ct).ConfigureAwait(false);
        if (!approve)
            return true;

        var audience = new NotificationAudience.TheseCharacters(
            reviewed.Panel.Members.Select(member => member.Character).ToArray());
        await projections.ProjectAsync(audience, reviewed.Panel, ct).ConfigureAwait(false);
        if (await GuildRosterProjection.BuildAsync(reviewed.Roster, sessions, channels, ct).ConfigureAwait(false) is { } snapshot)
            await projections.ProjectAsync(audience, new GuildRosterChanged(snapshot), ct).ConfigureAwait(false);
        return true;
    }

    private static byte ApplyError(GuildMutationStatus status) => status switch
    {
        GuildMutationStatus.GuildNotFound => 0x15,
        GuildMutationStatus.AlreadyMember => 0x12,
        GuildMutationStatus.InvalidText => 0x9F,
        _ => 0x17,
    };

    private static byte ApproveError(GuildMutationStatus status) => status switch
    {
        GuildMutationStatus.AlreadyMember => 0x27,
        _ => 0x01,
    };

    private sealed record ApplyResult(GuildApplyReply Reply, GuildApplicationQueueSnapshot? Queue);
    private sealed record ListResult(bool Authorized, IReadOnlyList<GuildApplicationEntry> Entries);
    private sealed record CancelResult(bool Succeeded, GuildApplicationQueueSnapshot? Queue);
    private sealed record ReviewResult(bool Accepted, byte Error, IReadOnlyList<GuildApplicationEntry>? Entries,
        GuildApplicationQueueSnapshot? Queue, GuildInfoPanel Panel, IReadOnlyList<GuildRosterEntry> Roster);
}
