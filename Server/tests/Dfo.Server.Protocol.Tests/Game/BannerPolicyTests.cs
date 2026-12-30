using Dfo.Server.Data.Banners;
using Dfo.Server.Protocol.Game.Banners;
using Dfo.Server.Protocol.Game.SelectCharacter.Entry;

namespace Dfo.Server.Protocol.Tests.Game;

public sealed class BannerPolicyTests
{
    [Theory]
    [InlineData(true, true, "42414E52FD070000474D49310B000080")]
    [InlineData(false, false, "42414E5200000000474D49310B000000")]
    public void Policy_is_separate_from_real_schedule_state(bool master, bool initial, string expected)
    {
        var message = new BannerPolicyMessage(new BannerSettings(11, master, 0x7fd), initial);
        Assert.Equal(0x033F, message.Type);
        Assert.Equal(expected, Convert.ToHexString(message.EncodeBody()));
        Assert.True(SessionEntrySlots.OrderOf(SessionEntrySlots.BannerSettings) < SessionEntrySlots.OrderOf(SessionEntrySlots.BatchEvents));
    }
}
