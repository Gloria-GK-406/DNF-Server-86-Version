using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Parties;

/// <summary>Checks ordinary invitations and applications before recording or accepting the request.</summary>
public interface IPartyInvitationDomainService
{
    /// <summary>Resolve the actual recipient before checking a new request through a clicked member.</summary>
    ValueTask<bool> RejectBlockedRequestAsync(CharacterId sender, CharacterId target, CancellationToken cancellationToken);

    /// <summary>Reject a blocked pair and withdraw any pending request in this direction.</summary>
    ValueTask<bool> RejectBlockedAsync(CharacterId sender, CharacterId recipient, CancellationToken cancellationToken);
}
