using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class PhantomForgingTicketTests
{
    [Dfo.Server.Testing.PvfTheory]
    [InlineData(94999, 5)]
    [InlineData(95000, 6)]
    public async Task Random_forging_checks_target_before_drawing_and_overwrites_stage(int roll, byte stage)
    {
        using var shop = new CeraShopFixture(useArchive: true);
        var rules = shop.Host.Services.GetRequiredService<IEquipmentUpgradeRuleService>();
        var denied = await rules.DecideForgingAsync(101000028, 45, 7, 490000699, _ => throw new InvalidOperationException(),
            default, EquipmentForgingMode.RandomTicket);
        Assert.Equal(EquipmentForgingRejection.InvalidRequest, denied.Rejection);
        Assert.Equal(0, denied.MaterialCount);
        var allowed = await rules.DecideForgingAsync(101000596, 45, 7, 490000699, _ => roll, default, EquipmentForgingMode.RandomTicket);
        Assert.Equal(EquipmentForgingRejection.None, allowed.Rejection);
        Assert.Equal(stage, allowed.NewLevel);
        Assert.Equal(1, allowed.MaterialCount);
    }
}
