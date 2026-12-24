using System.Buffers.Binary;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.EquipmentEffectRune;

/// <summary>
/// CMD 0x039F <c>ADD_EQUIPMENT_EFFECT</c>: 22-byte body where bytes 0..13 are uninitialized stack bytes
/// in A21 (<c>0x016EF2E0</c>), bytes 14..17 are the target weapon Main slot (<c>i32</c>), and bytes 18..21
/// are the rune Main slot (<c>i32</c>).
/// </summary>
public sealed record AddEquipmentEffectRequest(
    GameMessageMetadata Metadata,
    int TargetSlot,
    int RuneSlot,
    bool Valid = true)
    : IEffectSettlementRequest
{
    public ClientMessageType MessageType => ClientMessageType.GameAddEquipmentEffect;
    public ReplayProjectionNeeds MinimumReplayNeeds => ReplayProjectionNeeds.Inventory;
}

public sealed record AddEquipmentEffectResponse(
    bool Success,
    byte ErrorCode = 0,
    int TargetItemId = 0,
    uint EffectId = 0,
    int TargetSlot = 0) : IGameCmdMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameAddEquipmentEffect;
}

internal sealed class AddEquipmentEffectDecoder(ILogger<AddEquipmentEffectDecoder> logger) : IGameMessageDecoder
{
    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body)
    {
        if (body.Length != 22)
        {
            logger.LogWarning("ADD_EQUIPMENT_EFFECT invalid body length={Length} hex={Body}",
                body.Length, Convert.ToHexString(body[..Math.Min(body.Length, 32)]));
            return new AddEquipmentEffectRequest(metadata, -1, -1, Valid: false);
        }

        return new AddEquipmentEffectRequest(
            metadata,
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(14, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(18, 4)));
    }
}

internal static class AddEquipmentEffectPayloadCodec
{
    /// <summary>
    /// A21 <c>0x0110EEE0</c> checks <c>result != 0</c>, then reads 16 bytes (<c>ReadBytes(buf, 0x10)</c>)
    /// and forwards <c>(&amp;buf[4], u32(buf[8]))</c> to UI window <c>0x2BD</c> (<c>0x01265F00</c>):
    /// <c>buf[4..7]</c> = target item template ID, <c>buf[8..11]</c> = effect ID (0 = removed),
    /// <c>buf[12..15]</c> = target Main inventory slot.
    /// </summary>
    public static byte[] Encode(AddEquipmentEffectResponse message)
    {
        if (!message.Success) return [0, message.ErrorCode];
        var body = new byte[17];
        body[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(5, 4), message.TargetItemId);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9, 4), message.EffectId);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13, 4), message.TargetSlot);
        return body;
    }
}

internal sealed class AddEquipmentEffectEncoder : GameCmdMessageEncoder<AddEquipmentEffectResponse>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(AddEquipmentEffectResponse message) =>
        OnePayload(message, AddEquipmentEffectPayloadCodec.Encode(message));
}

public sealed record GameAddEquipmentEffectCommand(NetworkDispatchContext Dispatch, AddEquipmentEffectRequest Input)
    : IProtocolCommand<EquipmentEffectRuneResult>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

public sealed class GameAddEquipmentEffectCommandHandler(
    IOnlineUserQueryDomainService onlineUsers,
    ISelectedSessionDomainService sessions,
    IEquipmentEffectRuneDomainService runes,
    ICommandWorkUnits units,
    ICommandProjections projections,
    IGameCommandOutbox outbox,
    ILogger<GameAddEquipmentEffectCommandHandler> logger)
    : ICommandHandler<GameAddEquipmentEffectCommand, EquipmentEffectRuneResult>
{
    public async ValueTask<EquipmentEffectRuneResult> HandleAsync(
        CommandExecutionContext context,
        GameAddEquipmentEffectCommand command,
        CancellationToken ct)
    {
        var requestContext = context.Request
            ?? throw new InvalidOperationException("Add equipment effect requires its explicit request.");
        var request = command.Input;
        var session = sessions.FindByConnection(command.Dispatch.Connection.ConnectionId);
        if (session is null || requestContext is CommandRequestContext.ProtocolEffectRejected
            || !request.Valid
            || request.TargetSlot is < 0 or > short.MaxValue
            || request.RuneSlot is < 0 or > short.MaxValue
            || request.TargetSlot == request.RuneSlot
            || !onlineUsers.TryGetByConnection(command.Dispatch.Connection.ConnectionId, out var online)
            || online is null)
        {
            await Refuse(command.Dispatch, ct, 0x11).ConfigureAwait(false);
            return new(EquipmentEffectRuneRejection.InvalidRequest);
        }

        BusinessSlot target;
        BusinessSlot rune;
        try
        {
            target = A21InventoryLayout.ToBusinessSlot(new(InventoryContainerType.Main, request.TargetSlot));
            rune = A21InventoryLayout.ToBusinessSlot(new(InventoryContainerType.Main, request.RuneSlot));
        }
        catch (InventorySlotMappingException)
        {
            await Refuse(command.Dispatch, ct, 0x11).ConfigureAwait(false);
            return new(EquipmentEffectRuneRejection.InvalidRequest);
        }

        if (requestContext is not CommandRequestContext.ProtocolEffectSelected selected || session != selected.Recipient.Session)
            throw new InvalidOperationException("Add equipment effect requires its originally selected actor.");

        var result = await units.WriteAsync(
            context,
            new("add-equipment-effect", [selected.Recipient], CommandWorkUnitKind.MainSettlement),
            (unit, token) => runes.ApplyAsync(session, rune, target, unit.Footprint, token),
            ct).ConfigureAwait(false);

        if (result.Receipt is not { } receipt)
        {
            logger.LogInformation(
                "ADD_EQUIPMENT_EFFECT refused character={Character} rune={Rune} target={Target} reason={Reason}",
                session.CharacterId.Value, rune, target, result.Rejection);
            await Refuse(command.Dispatch, ct, ErrorCode(result.Rejection)).ConfigureAwait(false);
            return result;
        }

        var targetGameSlot = A21InventoryLayout.ToGameSlot(receipt.TargetSlot);
        var response = new AddEquipmentEffectResponse(
            true,
            TargetItemId: receipt.Target.ItemId,
            EffectId: receipt.AppliedEffectId,
            TargetSlot: targetGameSlot.Index);
        logger.LogInformation(
            "ADD_EQUIPMENT_EFFECT character={Character} rune={Rune}({RuneItem}) target={Target}({TargetItem}) effect={Effect}",
            receipt.Session.CharacterId.Value, receipt.RuneSlot, receipt.RuneItemId,
            receipt.TargetSlot, receipt.Target.ItemId, receipt.AppliedEffectId);

        await projections.ProjectAsync(
            new NotificationAudience.TheseCharacters([receipt.Session.CharacterId]),
            new EquipmentEffectRuneCompleted(receipt, response),
            ct).ConfigureAwait(false);
        return result;
    }

    // Mapped directly to A21 0x0110EEE0 jump table error codes.
    private static byte ErrorCode(EquipmentEffectRuneRejection rejection) => rejection switch
    {
        EquipmentEffectRuneRejection.RuneUnavailable => 0x16,   // 0x067D 材料不足
        EquipmentEffectRuneRejection.TargetUnavailable => 0x04, // 0x069F 缺少物品
        EquipmentEffectRuneRejection.NotEquipment => 0x13,      // 0x069A 只能放入装备
        EquipmentEffectRuneRejection.SealedTarget => 0x12,      // 0x069E 该物品已封装
        _ => 0x11,                                              // 0x0679 使用非正常物品
    };

    private ValueTask Refuse(NetworkDispatchContext context, CancellationToken ct, byte errorCode) =>
        outbox.RegisterCmdAsync(context.Connection.ConnectionId,
            new AddEquipmentEffectResponse(false, errorCode), ct);
}

public sealed record EquipmentEffectRuneCompleted(
    EquipmentEffectRuneReceipt Receipt,
    AddEquipmentEffectResponse Response) : INotification<EquipmentEffectRuneCompleted>;

public sealed class EquipmentEffectRuneCompletedHandler(
    ISelectedSessionDomainService sessions,
    IBusinessInventorySlotDomainService inventory)
    : INotificationHandler<EquipmentEffectRuneCompleted>
{
    public async ValueTask<IReadOnlyList<IServerNetworkMessage>> ComposeAsync(
        NotificationRecipient recipient,
        EquipmentEffectRuneCompleted notification,
        CancellationToken ct)
    {
        var receipt = notification.Receipt;
        if (recipient.CharacterId != receipt.Session.CharacterId
            || recipient.ConnectionId != receipt.Session.ConnectionId
            || !sessions.IsInWorld(receipt.Session))
            return [];

        var rune = inventory.Find(receipt.Session.CharacterId, receipt.RuneSlot);
        var target = inventory.Find(receipt.Session.CharacterId, receipt.TargetSlot);
        if (rune is null || target is null) return [];

        var runeCore = (await rune.Container.GetAsync(rune.Slot.Index, ct).ConfigureAwait(false))?.Snapshot.ToCore();
        var targetCore = (await target.Container.GetAsync(target.Slot.Index, ct).ConfigureAwait(false))?.Snapshot.ToCore();

        var messages = new List<IServerNetworkMessage>(3);
        AddSlot(messages, receipt.RuneSlot, runeCore, receipt.PreparedAt);
        AddSlot(messages, receipt.TargetSlot, targetCore, receipt.PreparedAt);
        messages.Add(notification.Response);
        return messages;
    }

    private static void AddSlot(
        List<IServerNetworkMessage> messages,
        BusinessSlot slot,
        InventoryItemCoreState? core,
        DateTimeOffset at)
    {
        var game = A21InventoryLayout.ToGameSlot(slot);
        messages.Add(core is null
            ? GameInventoryDelivery.ClearedSlotNotification(game.Space, game.Index, at)
            : GameInventoryDelivery.Notification(new CommittedInventoryUpdateState(
                game.Space, [new InventoryItemState(null, game.Index, core)], at)));
    }
}

public sealed class AddEquipmentEffectHandler(ICommandBus commands)
    : ClientMessageHandler<AddEquipmentEffectRequest>,
        Dfo.Server.Application.Dispatching.IProtocolCommandMessageHandler<GameAddEquipmentEffectCommand>
{
    protected override async ValueTask HandleMessageAsync(
        NetworkDispatchContext context,
        AddEquipmentEffectRequest message,
        CancellationToken ct) =>
        _ = await commands.SendAsync(new GameAddEquipmentEffectCommand(context, message), ct).ConfigureAwait(false);
}
