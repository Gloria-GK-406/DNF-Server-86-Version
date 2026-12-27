using Dfo.Server.Abstractions.Relations;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Relations;

/// <summary>Peer interactions require both directions. Mail and chat use their own recipient checks.</summary>
internal static class BlacklistQuery
{
    public static async ValueTask<bool> IsBlockedPairAsync(this ICharacterRelationQueryDomainService relations,
        CharacterId first, CharacterId second, CancellationToken ct) =>
        await relations.ExistsAsync(first, second, CharacterRelationKind.Blacklist, ct).ConfigureAwait(false)
        || await relations.ExistsAsync(second, first, CharacterRelationKind.Blacklist, ct).ConfigureAwait(false);
}
