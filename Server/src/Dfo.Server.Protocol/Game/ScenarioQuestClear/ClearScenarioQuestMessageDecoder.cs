using System.Buffers.Binary;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.ScenarioQuestClear;

internal sealed class ClearScenarioQuestMessageDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage? Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body)
    {
        if (body.Length != sizeof(uint))
            throw new InvalidDataException("SCENARIO_MODE_CLEAR_QUEST requires exactly a u32 quest id.");
        return new ClearScenarioQuestRequest(metadata, BinaryPrimitives.ReadUInt32LittleEndian(body));
    }
}
