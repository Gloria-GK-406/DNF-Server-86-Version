using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Application.Notifications;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.EquipmentEffectRune;

internal static class EquipmentEffectRuneRegistration
{
    internal static IServiceCollection AddEquipmentEffectRuneSlice(this IServiceCollection services)
    {
        services.AddGameCmdMessageDecoder<AddEquipmentEffectDecoder>(ClientMessageType.GameAddEquipmentEffect);
        services.AddGameCmdMessageEncoder<AddEquipmentEffectResponse, AddEquipmentEffectEncoder>();
        services.AddProtocolCommandHandler<GameAddEquipmentEffectCommand, EquipmentEffectRuneResult, GameAddEquipmentEffectCommandHandler>(
            [CommandRegistrationExit.CommittedReplayCurrentStateBatch],
            new ProtocolCommandMessageBinding(ClientMessageType.GameAddEquipmentEffect, typeof(AddEquipmentEffectRequest)));
        services.AddNotificationHandler<EquipmentEffectRuneCompleted, EquipmentEffectRuneCompletedHandler>();
        services.RegisterProtocolMessageHandler<AddEquipmentEffectHandler, AddEquipmentEffectRequest, GameAddEquipmentEffectCommand>(
            ClientMessageType.GameAddEquipmentEffect);
        return services;
    }
}
