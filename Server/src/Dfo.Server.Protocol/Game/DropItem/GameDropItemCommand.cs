using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.DropItem;

public sealed record GameDropItemCommand(NetworkDispatchContext Dispatch, DropItemRequest Input) : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

public sealed class GameDropItemCommandHandler(IGameCommandOutbox outbox) : ICommandHandler<GameDropItemCommand, bool>
{
    public async ValueTask<bool> HandleAsync(CommandExecutionContext context,
        GameDropItemCommand command, CancellationToken cancellationToken)
    {
        // No debit until ground ownership and lossless instance transfer are defined.
        await outbox.RegisterCmdAsync(command.Dispatch.Connection.ConnectionId,
            new DropItemResponse(command.Input.Slot.Space), cancellationToken).ConfigureAwait(false);
        return false;
    }
}
