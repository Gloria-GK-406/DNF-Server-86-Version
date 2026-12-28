using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Settlement;

/// <summary>Clears one outgrown main quest within the caller's transaction, without cost or reward.</summary>
public interface IScenarioQuestClearDomainService
{
    ValueTask<QuestClearCouponResult> ClearAsync(SelectedSessionIdentity session, int questId,
        DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken cancellationToken);
}
