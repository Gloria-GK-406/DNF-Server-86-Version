using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Inventory;

public interface IEquipmentEffectRuneDomainService
{
    ValueTask<EquipmentEffectRuneResult> ApplyAsync(
        SelectedSessionIdentity session,
        BusinessSlot runeSlot,
        BusinessSlot targetSlot,
        IEffectFootprintRecorder footprint,
        CancellationToken cancellationToken);
}
