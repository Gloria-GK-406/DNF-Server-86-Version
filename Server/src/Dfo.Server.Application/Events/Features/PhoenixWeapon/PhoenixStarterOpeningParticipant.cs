using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Events;

internal sealed class PhoenixStarterOpeningParticipant(IPhoenixWeaponDomainService phoenix, PhoenixWeaponRuleService rules)
    : IPackageOpeningParticipant
{
    public OpeningPackageActivity Activity => OpeningPackageActivity.PhoenixWeapon;
    public bool Handles(int itemId) => rules.HandlesStarterBox(itemId);

    public async ValueTask<PackageOpeningParticipation> PrepareAsync(SelectedSessionIdentity session, int sourceItemId, ItemLifetime sourceLifetime,
        ImmutableArray<OpeningPreparedGrant> grants, DateTimeOffset now, CancellationToken ct)
    {
        if (sourceItemId != rules.StarterBox || grants is not [var weapon] || weapon.Reward.Count != 1
            || weapon.Item.Placement.WorldClass != ItemWorldClass.Equipment)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "凤凰武器礼盒必须选出一把武器。");

        var starter = await phoenix.PrepareStarterOpeningAsync(session, weapon.Item.ItemId, now, ct).ConfigureAwait(false);
        var expiration = weapon.Expiration == 0 ? starter.Deadline : Math.Min(starter.Deadline, weapon.Expiration);
        return new([weapon with { Expiration = expiration }], ItemDeliveryMode.InventoryOnly,
            (receipt, token) => phoenix.RegisterStarterWeaponAsync(session, starter,
                receipt.Rewards.Single().Snapshot ?? throw new InvalidDataException("Phoenix weapon snapshot was not returned."),
                now, token));
    }
}
