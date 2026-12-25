using Dfo.Server.Data.Networking;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;

namespace Dfo.Server.Protocol.Game.DropItem;

public sealed class DropItemHandler(ICommandBus commands) : ClientMessageHandler<DropItemRequest>, IProtocolCommandMessageHandler<GameDropItemCommand>
{
    protected override async ValueTask HandleMessageAsync(NetworkDispatchContext context,
        DropItemRequest message, CancellationToken cancellationToken) =>
        _ = await commands.SendAsync(new GameDropItemCommand(context, message), cancellationToken).ConfigureAwait(false);
}
