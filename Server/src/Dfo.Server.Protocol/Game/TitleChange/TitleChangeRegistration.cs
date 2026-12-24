using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Application.Notifications;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.TitleChange;

internal static class TitleChangeRegistration
{
    internal static IServiceCollection AddTitleChangeSlice(this IServiceCollection services)
    {
        services.AddGameCmdMessageDecoder<TitleChangeDecoder>(ClientMessageType.GameUseTitleChangeItem);
        services.AddGameCmdMessageEncoder<TitleChangeResponse, TitleChangeEncoder>();
        services.AddProtocolCommandHandler<GameUseTitleChangeItemCommand, TitleChangeResult, GameUseTitleChangeItemCommandHandler>(
            new[] { CommandRegistrationExit.CommittedReplayCurrentStateBatch },
            new ProtocolCommandMessageBinding(ClientMessageType.GameUseTitleChangeItem, typeof(TitleChangeRequest)));
        services.AddNotificationHandler<TitleChangeCompleted, TitleChangeCompletedHandler>();
        services.RegisterProtocolMessageHandler<TitleChangeHandler, TitleChangeRequest, GameUseTitleChangeItemCommand>(
            ClientMessageType.GameUseTitleChangeItem);
        return services;
    }
}
