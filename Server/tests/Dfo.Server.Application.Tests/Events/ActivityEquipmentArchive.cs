using Dfo.Pvf.Tests.Support;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Application.Tests.Events;

internal sealed class ActivityEquipmentArchive : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"activity-equipment-{Guid.NewGuid():N}.pvf");

    public PvfArchiveProvider Provider { get; }
    public PvfActivityStackableIndex Stackables { get; }
    public ItemPlacementRuleService Items { get; }
    public ItemUseRuleService ItemUse { get; }
    public PvfPackageOpeningDefinitionSource Packages { get; }

    public ActivityEquipmentArchive(PvfArchiveBuilder builder)
    {
        // Reward eligibility uses the same catalog and service classifications as opening the box.
        builder.AddScript("creature", "creature.lst").Int(27).Quoted("unused.cre").End();
        builder.AddScript("etc", "premiumlist_new.etc").Tag("[type]").Int(1).End();
        builder.AddScript("etc", "accountcargo.etc").Tag("[required level]").Int(60).End();
        builder.AddScript("etc", "cerashop.etc").Tag("[item]").End();
        File.WriteAllBytes(path, builder.Build());
        Provider = new(new PvfContentOptions { ArchivePath = path });
        Stackables = new(Provider);
        var placements = new PvfItemPlacementDefinitionSource(Provider);
        Items = new(placements, new PvfEquipmentSlotDefinitionSource(Provider));
        ItemUse = new(new PvfItemUseRuleDefinitionSource(Provider));
        Packages = new(Provider, new PvfCeraShopDefinitionSource(Provider), placements);
    }

    public void Dispose()
    {
        Provider.Dispose();
        File.Delete(path);
    }
}
