using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Relations;
using Dfo.Server.Application.Relations;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Parties;

internal sealed class PartyInvitationDomainService(ICharacterRelationQueryDomainService relations, PartyService parties)
    : IPartyInvitationDomainService
{
    public ValueTask<bool> RejectBlockedRequestAsync(CharacterId sender, CharacterId target, CancellationToken cancellationToken) =>
        RejectBlockedAsync(sender, parties.RequestRecipient(sender, target), cancellationToken);

    public async ValueTask<bool> RejectBlockedAsync(CharacterId sender, CharacterId recipient, CancellationToken cancellationToken)
    {
        if (!await relations.IsBlockedPairAsync(sender, recipient, cancellationToken).ConfigureAwait(false))
            return false;
        parties.CancelInvitation(sender, recipient);
        return true;
    }
}
