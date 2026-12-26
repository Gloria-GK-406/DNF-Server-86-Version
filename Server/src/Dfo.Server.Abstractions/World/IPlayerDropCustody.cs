using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.World;

public sealed record PlayerDropKey(Guid Id, DungeonRunId Run, CharacterId Owner);

public sealed record PlayerDropReceipt(DungeonRunId Run, long RoomVersion, ushort Number, ItemSnapshot? Item);

public interface IPlayerDropDomainService
{
    ValueTask<int> DestroyExpiredDropsAsync(CancellationToken ct);
    ValueTask<PlayerDropReceipt?> DropAsync(SelectedSessionIdentity actor, BusinessSlot? slot, int count,
        ushort sequence, ushort x, ushort y, ushort sourceSlot, CancellationToken ct);
}

public interface IPlayerDropRecovery
{
    ValueTask<BusinessSlot?> RestoreAsync(PlayerDropKey key, DungeonGroundItem piece, CancellationToken ct);
    ValueTask<int?> RecoverGoldAsync(PlayerDropKey key, int count, CancellationToken ct);
}

public interface IPlayerDropCustody
{
    ValueTask HoldAsync(PlayerDropKey key, ItemRecord? record, int count, CancellationToken ct);
    ValueTask<ItemRecord?> TakeDropAsync(PlayerDropKey key, int itemId, int count, CancellationToken ct);
    ValueTask<IReadOnlyList<(PlayerDropKey Key, int ItemId, int Count)>> ListDropsAsync(CancellationToken ct);
}
