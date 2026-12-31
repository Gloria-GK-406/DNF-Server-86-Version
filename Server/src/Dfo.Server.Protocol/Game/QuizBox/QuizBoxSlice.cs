using Dfo.Server.Abstractions.Effects;
using System.Buffers.Binary;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.QuizBox;

internal sealed record QuizOpenResponse(int Value) : IGameCmdMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameQuizOpen;
}
internal sealed class QuizOpenEncoder : GameCmdMessageEncoder<QuizOpenResponse>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(QuizOpenResponse message)
    {
        var data = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), message.Value);
        return OnePayload(message, GameCmdEnvelope.Accept(data));
    }
}

public sealed record QuizOpenRequest(GameMessageMetadata Metadata, byte[] Data) : IClientNetworkMessage
{
    public ClientMessageType MessageType => ClientMessageType.GameQuizOpen;
}
internal sealed class QuizOpenDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body) =>
        new QuizOpenRequest(metadata, body.Length == 20 ? body.ToArray() : []);
}
public sealed record QuizOpenCommand(NetworkDispatchContext Dispatch, QuizOpenRequest Request) : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Request;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Request.Metadata);
}
public sealed class QuizOpenHandler(ICommandBus commands)
    : ClientMessageHandler<QuizOpenRequest>, IProtocolCommandMessageHandler<QuizOpenCommand>
{
    protected override async ValueTask HandleMessageAsync(NetworkDispatchContext context, QuizOpenRequest message, CancellationToken ct) =>
        _ = await commands.SendAsync(new QuizOpenCommand(context, message), ct);
}

public sealed record QuizAnswerRequest(GameMessageMetadata Metadata, byte[] Data) : IEffectSettlementRequest
{
    public ReplayProjectionNeeds MinimumReplayNeeds => ReplayProjectionNeeds.Inventory;
    public ClientMessageType MessageType => ClientMessageType.GameQuizAnswer;
}
internal sealed class QuizAnswerDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body) =>
        new QuizAnswerRequest(metadata, body.Length == 24 ? body.ToArray() : []);
}
public sealed record QuizAnswerCommand(NetworkDispatchContext Dispatch, QuizAnswerRequest Request) : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Request;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Request.Metadata);
}
public sealed class QuizAnswerHandler(ICommandBus commands)
    : ClientMessageHandler<QuizAnswerRequest>, IProtocolCommandMessageHandler<QuizAnswerCommand>
{
    protected override async ValueTask HandleMessageAsync(NetworkDispatchContext context, QuizAnswerRequest message, CancellationToken ct) =>
        _ = await commands.SendAsync(new QuizAnswerCommand(context, message), ct);
}

internal sealed class QuizOpenCommandHandler(ISelectedSessionDomainService sessions,
    IQuizBoxDomainService boxes, ICommandWorkUnits units, IGameCommandOutbox outbox,
    ILogger<QuizOpenCommandHandler> log) : ICommandHandler<QuizOpenCommand, bool>
{
    public async ValueTask<bool> HandleAsync(CommandExecutionContext context, QuizOpenCommand cmd, CancellationToken ct)
    {
        var connection = cmd.Dispatch.Connection;
        var request = cmd.Request;
        if (request.Data.Length != 20 || GameRequestFreshness.IsStale(request.Metadata)
            || !sessions.TryGetInWorld(connection.ConnectionId, out var session)) return false;
        var item = BinaryPrimitives.ReadInt32LittleEndian(request.Data.AsSpan(14));
        var slot = BinaryPrimitives.ReadInt16LittleEndian(request.Data.AsSpan(18));
        if (item <= 0) return false;
        BusinessSlot source;
        try { source = OpeningWireSlots.FromMain(slot); }
        catch (OpeningRejectedException) { return false; }
        var recipient = new SelectedSessionRecipient(session, connection, request.Metadata);
        var value = await units.WriteAsync(context, new("QuizOpen", [recipient]),
            async (_, token) => await boxes.OpenAsync(session, source, item, token).ConfigureAwait(false) ?? 0, ct).ConfigureAwait(false);
        if (!sessions.IsInWorld(session) || value == 0) return false;
        log.LogInformation("Quiz opened character={Character} item={Item} slot={Slot}", session.CharacterId, item, slot);
        await outbox.RegisterBatchAsync(connection, [new QuizOpenResponse(value)], ct).ConfigureAwait(false);
        return true;
    }
}

internal static class QuizBoxRegistration
{
    internal static void Add(IServiceCollection services)
    {
        services.AddGameCmdMessageEncoder<QuizOpenResponse, QuizOpenEncoder>();

        services.AddGameCmdMessageDecoder<QuizOpenDecoder>(ClientMessageType.GameQuizOpen);
        services.AddProtocolCommandHandler<QuizOpenCommand, bool, QuizOpenCommandHandler>(
            new ProtocolCommandMessageBinding(ClientMessageType.GameQuizOpen, typeof(QuizOpenRequest)));
        services.RegisterProtocolMessageHandler<QuizOpenHandler, QuizOpenRequest, QuizOpenCommand>(ClientMessageType.GameQuizOpen);

        services.AddGameCmdMessageDecoder<QuizAnswerDecoder>(ClientMessageType.GameQuizAnswer);
        services.AddProtocolCommandHandler<QuizAnswerCommand, bool, QuizAnswerCommandHandler>(
            new[] { CommandRegistrationExit.CommittedReplayCurrentStateBatch },
            new ProtocolCommandMessageBinding(ClientMessageType.GameQuizAnswer, typeof(QuizAnswerRequest)));
        services.RegisterProtocolMessageHandler<QuizAnswerHandler, QuizAnswerRequest, QuizAnswerCommand>(ClientMessageType.GameQuizAnswer);
    }
}
