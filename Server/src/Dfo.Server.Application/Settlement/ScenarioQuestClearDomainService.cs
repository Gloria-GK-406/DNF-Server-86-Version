using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Application.Quests;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Settlement;

internal sealed class ScenarioQuestClearDomainService(DirectQuestCompletionDomainService quests)
    : IScenarioQuestClearDomainService
{
    public async ValueTask<QuestClearCouponResult> ClearAsync(SelectedSessionIdentity session, int questId,
        DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken cancellationToken) =>
        (await quests.CompleteDirectlyAsync(session, new DirectQuestTarget.OutgrownEpic(questId),
            now, footprint, cancellationToken).ConfigureAwait(false)).Clearance;
}
