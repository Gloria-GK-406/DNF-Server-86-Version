using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal interface IPackageOpeningParticipant
{
    OpeningPackageActivity Activity { get; }
    bool Handles(int itemId);

    ValueTask<PackageOpeningParticipation> PrepareAsync(SelectedSessionIdentity session, int sourceItemId, ItemLifetime sourceLifetime,
        ImmutableArray<OpeningPreparedGrant> grants, DateTimeOffset now, CancellationToken ct);
}

/// <summary>Every step, including completion against the actual delivery receipt, runs within the opening work unit.</summary>
internal sealed record PackageOpeningParticipation(ImmutableArray<OpeningPreparedGrant> Grants, ItemDeliveryMode Delivery,
    Func<OpeningInventoryReceipt, CancellationToken, ValueTask> CompleteAsync);
