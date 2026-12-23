using System.Buffers.Binary;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.TitleChange;

/// <summary>CMD 0x03B0 USE_TITLE_CHANGE_ITEM: source item main-bag slot and target title main-bag slot.</summary>
public sealed record TitleChangeRequest(
    GameMessageMetadata Metadata, short SourceSlot, short TargetSlot)
    : IEffectSettlementRequest
{
    public ClientMessageType MessageType => ClientMessageType.GameUseTitleChangeItem;
    public ReplayProjectionNeeds MinimumReplayNeeds => ReplayProjectionNeeds.Inventory;
}

public sealed record TitleChangeResponse(
    bool Success, byte ErrorCode = 0, bool IsSuccessBranch = false, int ResultItemId = 0, int SourceItemId = 0)
    : IGameCmdMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameUseTitleChangeItem;
}

internal sealed class TitleChangeDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body)
    {
        if (body.Length != 4) return new TitleChangeRequest(metadata, -1, -1);
        return new TitleChangeRequest(metadata,
            BinaryPrimitives.ReadInt16LittleEndian(body),
            BinaryPrimitives.ReadInt16LittleEndian(body[2..]));
    }
}

internal static class TitleChangePayloadCodec
{
    public static byte[] Encode(TitleChangeResponse message)
    {
        if (!message.Success) return [0, message.ErrorCode];
        // A21 handler RVA 0x00D25930 (VA 0x01125930): u8 status(1) + u8 isSuccessBranch + u32 resultItemId + u32 sourceItemId.
        var body = new byte[10];
        body[0] = 1;
        body[1] = message.IsSuccessBranch ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(2), message.ResultItemId);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(6), message.SourceItemId);
        return body;
    }
}

internal sealed class TitleChangeEncoder : GameCmdMessageEncoder<TitleChangeResponse>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(TitleChangeResponse message) =>
        OnePayload(message, TitleChangePayloadCodec.Encode(message));
}

public sealed record GameUseTitleChangeItemCommand(NetworkDispatchContext Dispatch, TitleChangeRequest Input)
    : IProtocolCommand<TitleChangeResult>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

public sealed class GameUseTitleChangeItemCommandHandler(
    IOnlineUserQueryDomainService onlineUsers,
    ISelectedSessionDomainService sessions,
    ITitleChangeDomainService titleChanges,
    ICommandWorkUnits units, ICommandProjections projections,
    IGameCommandOutbox outbox, ILogger<GameUseTitleChangeItemCommandHandler> logger)
    : ICommandHandler<GameUseTitleChangeItemCommand, TitleChangeResult>
{
    public async ValueTask<TitleChangeResult> HandleAsync(CommandExecutionContext context,
        GameUseTitleChangeItemCommand command, CancellationToken ct)
    {
        var requestContext = context.Request ?? throw new InvalidOperationException("Title change requires its explicit request.");
        var request = command.Input;
        var session = sessions.FindByConnection(command.Dispatch.Connection.ConnectionId);
        if (session is null || requestContext is CommandRequestContext.ProtocolEffectRejected
            || request.SourceSlot < 0 || request.TargetSlot < 0 || request.SourceSlot == request.TargetSlot
            || !onlineUsers.TryGetByConnection(command.Dispatch.Connection.ConnectionId, out var online)
            || online is null)
        {
            await Refuse(command.Dispatch, ct).ConfigureAwait(false);
            return new(TitleChangeRejection.InvalidRequest);
        }

        BusinessSlot source;
        BusinessSlot target;
        try
        {
            source = A21InventoryLayout.ToBusinessSlot(new(InventoryContainerType.Main, request.SourceSlot));
            target = A21InventoryLayout.ToBusinessSlot(new(InventoryContainerType.Main, request.TargetSlot));
        }
        catch (InventorySlotMappingException)
        {
            await Refuse(command.Dispatch, ct).ConfigureAwait(false);
            return new(TitleChangeRejection.InvalidRequest);
        }

        if (requestContext is not CommandRequestContext.ProtocolEffectSelected selected || session != selected.Recipient.Session)
            throw new InvalidOperationException("Title change requires its originally selected actor.");

        var result = await units.WriteAsync(context,
            new("title-change", [selected.Recipient], CommandWorkUnitKind.MainSettlement),
            (unit, token) => titleChanges.UseAsync(session, source, target, unit.Footprint, token), ct)
            .ConfigureAwait(false);
        if (result.Receipt is not { } receipt)
        {
            logger.LogInformation("USE_TITLE_CHANGE_ITEM refused character={Character} source={Source} target={Target} reason={Reason}",
                session.CharacterId.Value, source, target, result.Rejection);
            await Refuse(command.Dispatch, ct, ErrorCode(result.Rejection)).ConfigureAwait(false);
            return result;
        }

        await projections.ProjectAsync(new NotificationAudience.TheseCharacters([receipt.Session.CharacterId]),
            new TitleChangeCompleted(receipt, new TitleChangeResponse(true,
                IsSuccessBranch: receipt.IsSuccessBranch,
                ResultItemId: receipt.ResultItemId,
                SourceItemId: receipt.SourceItemId)), ct).ConfigureAwait(false);
        return result;
    }

    // A21 handler RVA 0x00D25A85 explicitly maps 0x04, 0x11, 0x13 after the shared error dispatcher.
    private static byte ErrorCode(TitleChangeRejection rejection) => rejection switch
    {
        TitleChangeRejection.UnsupportedContent => 0x11,
        _ => 0x13,
    };

    private ValueTask Refuse(NetworkDispatchContext context, CancellationToken ct, byte errorCode = 0x13) =>
        outbox.RegisterCmdAsync(context.Connection.ConnectionId,
            new TitleChangeResponse(false, errorCode), ct);
}

public sealed record TitleChangeCompleted(TitleChangeReceipt Receipt, TitleChangeResponse Response)
    : INotification<TitleChangeCompleted>;

public sealed class TitleChangeCompletedHandler(
    ISelectedSessionDomainService sessions,
    ICharacterInventoryEntryDomainService characterInventories,
    IAccountInventoryEntryDomainService accountInventories)
    : INotificationHandler<TitleChangeCompleted>
{
    public async ValueTask<IReadOnlyList<IServerNetworkMessage>> ComposeAsync(
        NotificationRecipient recipient, TitleChangeCompleted notification, CancellationToken ct)
    {
        var receipt = notification.Receipt;
        if (recipient.CharacterId != receipt.Session.CharacterId
            || recipient.ConnectionId != receipt.Session.ConnectionId
            || !sessions.IsInWorld(receipt.Session))
            return [];

        var character = await characterInventories.ReadCurrentAsync(receipt.Session.AccountId,
            receipt.Session.CharacterId, ct).ConfigureAwait(false);
        var account = await accountInventories.LoadAsync(receipt.Session.AccountId,
            receipt.Session.CharacterId, ct).ConfigureAwait(false);
        var messages = new List<IServerNetworkMessage>();
        if (character.Containers.SingleOrDefault(container => container.ContainerType == InventoryContainerType.Main) is { } main)
            messages.Add(new InventoryFullSnapshotMessage(main, character, account, receipt.PreparedAt));
        messages.Add(notification.Response);
        return messages;
    }
}

public sealed class TitleChangeHandler(ICommandBus commands)
    : ClientMessageHandler<TitleChangeRequest>,
        Dfo.Server.Application.Dispatching.IProtocolCommandMessageHandler<GameUseTitleChangeItemCommand>
{
    protected override async ValueTask HandleMessageAsync(NetworkDispatchContext context,
        TitleChangeRequest message, CancellationToken ct) =>
        _ = await commands.SendAsync(new GameUseTitleChangeItemCommand(context, message), ct).ConfigureAwait(false);
}
