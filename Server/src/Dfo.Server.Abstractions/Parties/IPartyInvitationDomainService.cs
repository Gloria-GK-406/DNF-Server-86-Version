using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Parties;

namespace Dfo.Server.Abstractions.Parties;

/// <summary>Checks ordinary invitations and applications before recording or accepting the request.</summary>
public interface IPartyInvitationDomainService
{
    /// <summary>Resolve the actual recipient before checking a new request through a clicked member.</summary>
    ValueTask<bool> RejectBlockedRequestAsync(CharacterId sender, CharacterId target, CancellationToken cancellationToken);

    /// <summary>On a blocked pair, distinguish a live invitation from an unrelated or expired response.</summary>
    ValueTask<PartyFailureReason> CheckBlockedAcceptanceAsync(CharacterId sender, CharacterId recipient, CancellationToken cancellationToken);
}
