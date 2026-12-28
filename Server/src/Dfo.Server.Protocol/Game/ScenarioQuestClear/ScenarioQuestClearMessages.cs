using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.ScenarioQuestClear;

/// <summary>
/// CMD 0x0315 <c>SCENARIO_MODE_CLEAR_QUEST</c>: the player confirmed closing an outgrown main quest
/// without its rewards.
/// </summary>
/// <remarks>The client's handler for a CMD of this type returns at once, so no acknowledgement is sent.</remarks>
public sealed record ClearScenarioQuestRequest(GameMessageMetadata Metadata, uint QuestId) : IEffectSettlementRequest
{
    public ReplayProjectionNeeds MinimumReplayNeeds => ReplayProjectionNeeds.Inventory | ReplayProjectionNeeds.Quests;
    public ClientMessageType MessageType => ClientMessageType.GameClearScenarioQuest;
}
