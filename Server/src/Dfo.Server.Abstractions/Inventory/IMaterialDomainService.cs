using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Inventory;

/// <summary>Online materials by ID. The caller owns the transaction and the cost policy.</summary>
public interface IMaterialDomainService
{
    ValueTask<ItemDeliveryReceipt> AddAsync(SelectedSessionIdentity owner, int itemId, int count, CancellationToken ct);
    ValueTask<long> CountAsync(SelectedSessionIdentity owner, int itemId, CancellationToken ct);
    ValueTask<bool> TryConsumeAsync(SelectedSessionIdentity owner, int itemId, int count, CancellationToken ct);
}
