using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.ScenarioQuestClear;

/// <summary>What the ScenarioQuestClear slice registers; called once from <see cref="Dfo.Server.Protocol.ProtocolModule"/>.</summary>
internal static class ScenarioQuestClearRegistration
{
    internal static IServiceCollection AddScenarioQuestClearSlice(this IServiceCollection services)
    {
        services.AddGameCmdMessageDecoder<ClearScenarioQuestMessageDecoder>(ClientMessageType.GameClearScenarioQuest);
        services.AddProtocolCommandHandler<GameClearScenarioQuestCommand, bool, GameClearScenarioQuestCommandHandler>(
            new[] { CommandRegistrationExit.CommittedReplayCurrentStateBatch },
            new ProtocolCommandMessageBinding(ClientMessageType.GameClearScenarioQuest, typeof(ClearScenarioQuestRequest)));
        services.RegisterProtocolMessageHandler<ClearScenarioQuestHandler, ClearScenarioQuestRequest, GameClearScenarioQuestCommand>(
            ClientMessageType.GameClearScenarioQuest);
        return services;
    }
}
