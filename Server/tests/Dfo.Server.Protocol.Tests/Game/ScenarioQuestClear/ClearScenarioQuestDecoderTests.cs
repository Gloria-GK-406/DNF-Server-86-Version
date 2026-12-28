using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.ScenarioQuestClear;

namespace Dfo.Server.Protocol.Tests.Game.ScenarioQuestClear;

public sealed class ClearScenarioQuestDecoderTests
{
    [Fact]
    public void The_body_is_the_whole_u32_quest_id()
    {
        var request = Assert.IsType<ClearScenarioQuestRequest>(
            new ClearScenarioQuestMessageDecoder().Decode(GameMessageMetadata.Empty, [0x2E, 0x07, 0x01, 0x00]));
        Assert.Equal(0x0001_072Eu, request.QuestId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5)]
    public void Any_other_length_is_rejected(int length) =>
        Assert.Throws<InvalidDataException>(() =>
            new ClearScenarioQuestMessageDecoder().Decode(GameMessageMetadata.Empty, new byte[length]));
}
