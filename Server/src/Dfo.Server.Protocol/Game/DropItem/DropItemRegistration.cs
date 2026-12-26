using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.DropItem;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.DropItem;

/// <summary>What the DropItem slice registers; called once from <see cref="Dfo.Server.Protocol.ProtocolModule"/>.</summary>
internal static class DropItemRegistration
{
    internal static IServiceCollection AddDropItemSlice(this IServiceCollection services)
    {
        services.AddGameCmdMessageDecoder<DropItemMessageDecoder>(ClientMessageType.GameDropItem);
        services.AddGameNotiMessageEncoder<PlayerDropNotification, PlayerDropEncoder>();
        services.AddGameCmdMessageEncoder<DropItemResponse, DropItemResponseEncoder>();
        services.AddProtocolCommandHandler<GameDropItemCommand, bool, GameDropItemCommandHandler>(
            new ProtocolCommandMessageBinding(ClientMessageType.GameDropItem, typeof(DropItemRequest)));
        services.RegisterProtocolMessageHandler<DropItemHandler, DropItemRequest, GameDropItemCommand>(ClientMessageType.GameDropItem);
        return services;
    }
}
