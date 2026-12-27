using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Relations;
using Dfo.Server.Application.Relations;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Parties;

namespace Dfo.Server.Application.Parties;

internal sealed class PartyInvitationDomainService(ICharacterRelationQueryDomainService relations, PartyService parties)
    : IPartyInvitationDomainService
{
    public async ValueTask<bool> RejectBlockedRequestAsync(CharacterId sender, CharacterId target, CancellationToken cancellationToken)
    {
        var recipient = parties.RequestRecipient(sender, target);
        if (!await relations.IsBlockedPairAsync(sender, recipient, cancellationToken).ConfigureAwait(false))
            return false;
        parties.CancelInvitation(sender, recipient);
        return true;
    }

    public async ValueTask<PartyFailureReason> CheckBlockedAcceptanceAsync(CharacterId sender, CharacterId recipient,
        CancellationToken cancellationToken)
    {
        if (!await relations.IsBlockedPairAsync(sender, recipient, cancellationToken).ConfigureAwait(false))
            return PartyFailureReason.None;

        // Consume only this direction and validate its lifetime and party generations before revealing a block.
        return parties.DeclineInvite(recipient, sender)
            ? PartyFailureReason.Blacklisted
            : PartyFailureReason.InviteNotFoundOrStale;
    }
}
