using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.LotteryOpening;

namespace Dfo.Server.Protocol.Tests.Game.LotteryOpening;

public sealed class LotteryProgressCodecTests
{
    [Fact]
    public void Captured_reset_uses_the_tail_and_requires_the_full_frame()
    {
        var bytes = Convert.FromHexString("8CFC223D0CF71A0018F71A004E434100000014B49800");
        var decoder = new LotteryResetDecoder();
        var request = Assert.IsType<LotteryResetRequest>(decoder.Decode(GameMessageMetadata.Empty, bytes));
        Assert.Equal(65, request.Slot);
        Assert.Equal(10007572, request.ItemId);
        Assert.Throws<InvalidDataException>(() => decoder.Decode(GameMessageMetadata.Empty, bytes[..21]));
        Assert.Equal(new byte[] { 0, 1 }, LotteryResetEncoder.Encode(new(false)));
        var success = LotteryResetEncoder.Encode(new(true));
        Assert.Equal(14, success.Length);
        Assert.Equal(1, success[0]);
        Assert.Equal(1, success[5]);
    }

    [Fact]
    public void Progress_keeps_original_one_based_indices_and_empty_reset_record()
    {
        var state = new LotteryProgressMessage(new(10007572, 8, [new(10004887, [0, 19]), new(10007572, [2, 8])]));
        Assert.Equal(0x0442, state.Type);
        var bytes = state.EncodeBody();
        Assert.Equal(204, bytes.Length);
        Assert.Equal(2, BitConverter.ToInt32(bytes));
        Assert.Equal(10007572, BitConverter.ToInt32(bytes, 4));
        Assert.Equal(9, BitConverter.ToInt32(bytes, 8));
        Assert.Equal(10007572, BitConverter.ToInt32(bytes, 12));
        Assert.Equal(new byte[] { 3, 9, 0 }, bytes[16..19]);
        Assert.Equal(new byte[] { 1, 20, 0 }, bytes[40..43]);
        var reset = new LotteryProgressMessage(new(10007572, null, [new(10007572, [])])).EncodeBody();
        Assert.Equal(-1, BitConverter.ToInt32(reset, 8));
        Assert.Equal(10007572, BitConverter.ToInt32(reset, 12));
        Assert.All(reset[16..], b => Assert.Equal(0, b));
    }
}
