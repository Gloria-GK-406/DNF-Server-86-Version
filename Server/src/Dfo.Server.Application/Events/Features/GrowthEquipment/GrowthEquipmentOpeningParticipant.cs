using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Events;

internal sealed class GrowthEquipmentOpeningParticipant(IGrowthEquipmentDomainService growthEquipment,
    GrowthEquipmentRuleService rules) : IPackageOpeningParticipant
{
    public OpeningPackageActivity Activity => OpeningPackageActivity.GrowthEquipment;
    public bool Handles(int itemId) => rules.HandlesBox(itemId);

    public async ValueTask<PackageOpeningParticipation> PrepareAsync(SelectedSessionIdentity session, int sourceItemId, ItemLifetime sourceLifetime,
        ImmutableArray<OpeningPreparedGrant> grants, DateTimeOffset now, CancellationToken ct)
    {
        if (sourceItemId != rules.WeaponBox)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "This growth box does not match the current event.");
        var opening = await growthEquipment.PrepareBoxOpeningAsync(session, sourceLifetime, now, ct).ConfigureAwait(false);
        if (grants is not [{ Reward.Count: 1 } weapon] || await rules.RewardsAsync(ct).ConfigureAwait(false) is not { } rewards
            || !rewards.WeaponPairs.ContainsKey(weapon.Reward.ItemId))
            throw new OpeningRejectedException(OpeningRejection.InvalidChoice, "Choose exactly one growth weapon.");
        var expiration = weapon.Expiration == 0 ? opening.Deadline : Math.Min(opening.Deadline, weapon.Expiration);
        return new([weapon with { Expiration = expiration }], ItemDeliveryMode.InventoryThenMail,
            (receipt, token) => growthEquipment.RegisterOpenedWeaponAsync(session, opening,
                receipt.Rewards.Single().Snapshot ?? throw new InvalidDataException("Opening the growth box did not produce a weapon."),
                token));
    }
}
