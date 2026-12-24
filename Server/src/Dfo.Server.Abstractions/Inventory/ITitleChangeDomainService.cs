using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Inventory;

/// <summary>Settles <c>CMD 0x03B0 USE_TITLE_CHANGE_ITEM</c> in the caller's transaction.</summary>
public interface ITitleChangeDomainService
{
    ValueTask<TitleChangeResult> UseAsync(SelectedSessionIdentity session, BusinessSlot sourceSlot,
        BusinessSlot targetSlot, IEffectFootprintRecorder footprint, CancellationToken cancellationToken);
}
