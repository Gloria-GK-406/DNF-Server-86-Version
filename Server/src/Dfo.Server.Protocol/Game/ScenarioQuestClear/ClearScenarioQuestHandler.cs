using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.ScenarioQuestClear;

public sealed class ClearScenarioQuestHandler(ICommandBus commands) : ClientMessageHandler<ClearScenarioQuestRequest>,
    IProtocolCommandMessageHandler<GameClearScenarioQuestCommand>
{
    protected override async ValueTask HandleMessageAsync(NetworkDispatchContext context, ClearScenarioQuestRequest message,
        CancellationToken ct) =>
        _ = await commands.SendAsync(new GameClearScenarioQuestCommand(context, message), ct).ConfigureAwait(false);
}
