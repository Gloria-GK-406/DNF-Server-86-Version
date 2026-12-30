using Dfo.Pvf.Tests.Support;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfEquipmentOutworldContentSourceTests
{
    [Theory]
    [InlineData("changed")]
    [InlineData("absent")]
    [InlineData("nested")]
    [InlineData("collision")]
    [InlineData("duplicate")]
    [InlineData("missing-count")]
    [InlineData("zero")]
    [InlineData("type")]
    public async Task Gold_purify_rows_supply_the_material_and_quantity_or_reject_ambiguous_data(string variant)
    {
        var builder = new PvfArchiveBuilder();
        var table = builder.AddScript("etc", "amplifyitem.etc")
            .Tag("[equip level const]").Int(55)
            .Tag("[purify material]").Int(10).Int(1)
            .Tag("[purify only material]").Int(20).Int(1)
            .Tag("[invest option]").Quoted("[all]").Int(30).Int(1)
            .Tag("[reinvest option]").Quoted("[all]").Int(40).Int(1)
            .Tag("[option data]");
        foreach (var option in new[] { "physical defense", "magical defense", "physical attack", "magical attack" })
            table.Quoted(option).Int(2500).Int(5);
        table.Tag("[rarity weight]");
        foreach (var rarity in new[] { "common", "uncommon", "rare", "unique", "epic", "chronicle", "legendary" })
            table.Quoted(rarity).Single(1f);
        if (variant != "absent")
        {
            if (variant == "nested") table.Tag("[unused group]");
            table.Tag("[gold purify material]").Int(variant == "collision" ? 20 : 50);
            if (variant == "type") table.Quoted("3");
            else if (variant != "missing-count") table.Int(variant == "zero" ? 0 : 3);
            table.Tag("[gold purify material]").Int(variant == "duplicate" ? 50 : 51).Int(2);
            if (variant == "nested") table.Tag("[/unused group]");
        }
        table.End();
        using var archive = new EquipmentContentArchive(builder);
        var content = await new PvfEquipmentOutworldContentSource(archive.Provider).GetAsync(default);

        if (variant is "changed" or "absent" or "nested")
        {
            Assert.NotNull(content);
            Assert.DoesNotContain(490001781, content.GoldPurifyMaterials.Keys);
            if (variant != "changed") Assert.Empty(content.GoldPurifyMaterials);
            else
            {
                Assert.Equal(3, content.GoldPurifyMaterials[50]);
                Assert.Equal(2, content.GoldPurifyMaterials[51]);
            }
        }
        else Assert.Null(content);
    }

    [SkippableFact]
    public async Task A21_amplify_table_defines_real_materials_attributes_and_admission()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentOutworldContentSource(provider);
        var table = await source.GetAsync(default);
        Assert.NotNull(table);
        Assert.Equal(55, table.MinimumEquipmentLevel);
        Assert.Equal(1, table.PurifyMaterials[1183]);
        Assert.Equal(1, table.ClearMaterials[10000408]);
        Assert.Equal(1, table.GoldPurifyMaterials[490001781]);
        Assert.DoesNotContain(10004425, table.GoldPurifyMaterials.Keys);
        Assert.Equal((byte)3, table.InvestMaterials[1184].Attribute);
        Assert.Equal((byte)3, table.TwistMaterials[1188].Attribute);
        Assert.Equal((byte)0, table.TwistMaterials[1284].Attribute);
        Assert.Equal(5, table.InitialValues[2][1]);
        Assert.Equal(5, table.InitialValues[2][4]);
        Assert.Equal(4, table.RollWeights.Count);
        var equipment = await new PvfEquipmentDefinitionSource(provider)
            .GetEquipmentAsync(101010339, default);
        Assert.NotNull(equipment);
        Assert.True(equipment.MinimumLevel >= table.MinimumEquipmentLevel);
        Assert.True(equipment.Rarity >= 2);
    }
}
