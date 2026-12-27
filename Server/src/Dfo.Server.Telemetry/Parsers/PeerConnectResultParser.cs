using System.Buffers.Binary;
using System.Text.Json;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Telemetry.Parsers;

/// <summary>A21 CMD 0x0061. Only result 1 has been observed. Keep the raw code and peer wire UID.</summary>
internal sealed class PeerConnectResultParser : ITelemetryPayloadParser
{
    public ClientMessageType MessageType => ClientMessageType.GamePeerConnectResult;

    public int SchemaVersion => 1;

    public TelemetryParseOutcome Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 3)
            return TelemetryParseOutcome.Failed(SchemaVersion,
                $"PEER_CONNECT_RESULT requires exactly 3 bytes, received {body.Length}.");

        var result = body[0];
        var peerWireUserId = BinaryPrimitives.ReadUInt16LittleEndian(body[1..]);
        return TelemetryParseOutcome.Parsed(SchemaVersion, $"result={result} peer={peerWireUserId}",
            JsonSerializer.Serialize(new { result, peerWireUserId }));
    }
}
