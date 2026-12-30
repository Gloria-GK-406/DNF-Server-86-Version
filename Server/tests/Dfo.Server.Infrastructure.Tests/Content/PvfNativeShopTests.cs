using Dfo.Pvf.Tests.Support;
using Dfo.Server.Application.PrivateStore;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfNativeShopTests
{
    [SkippableFact]
    public async Task Stock_doll_capacity_comes_from_the_native_zero_based_rank()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfPrivateStoreDollDefinitionSource(provider);
        Assert.True(await source.WarmAsync(default) > 0);
        var rules = new PrivateStoreRuleService(source);
        Assert.Equal(14, rules.Capacity(null));
        for (var i = 0; i < 3; i++) Assert.Equal(i + 1, rules.Capacity(2600471 + i));
        Assert.Null(rules.DollCapacity(7454));
    }

    [Theory]
    [InlineData(950001, 0, 1)]
    [InlineData(950002, 1, 2)]
    [InlineData(950003, 2, 3)]
    [InlineData(2600471, 2, 3)]
    public void Item_number_and_filename_do_not_choose_the_doll_capacity(int item, int rank, int lines)
    {
        using var archive = Doll(item, rank);
        var rules = new PrivateStoreRuleService(new PvfPrivateStoreDollDefinitionSource(archive.Provider));
        Assert.Equal(lines, rules.DollCapacity(item));
        Assert.Equal(lines, rules.Capacity(item));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("negative")]
    [InlineData("large")]
    [InlineData("quoted")]
    [InlineData("duplicate")]
    [InlineData("nested")]
    [InlineData("extra-operand")]
    [InlineData("wrong-type")]
    [InlineData("wrong-expert")]
    [InlineData("action")]
    [InlineData("extension")]
    [InlineData("equipment")]
    public void An_old_number_with_no_valid_doll_declaration_never_gets_a_stall(string defect)
    {
        using var archive = Doll(2600471, 1, defect);
        var rules = new PrivateStoreRuleService(new PvfPrivateStoreDollDefinitionSource(archive.Provider));
        Assert.Null(rules.DollCapacity(2600471));
        Assert.Equal(0, rules.Capacity(2600471));
        Assert.Equal(14, rules.Capacity(null));
    }

    private static Archive Doll(int item, int rank, string? defect = null)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(item).Quoted("new.stk").End();
        if (defect == "equipment") builder.AddScript("equipment", "equipment.lst").Int(item).Quoted("same.equ").End();
        var script = builder.AddScript("stackable", "new.stk")
            .Tag("[stackable type]").Quoted(defect == "wrong-type" ? "[material]" : "[expert town potion]").Int(0)
            .Tag("[expert type]").Quoted(defect == "wrong-expert" ? "[alchemist]" : "[doll_controller]");
        if (defect == "nested") script.Tag("[bonus]");
        if (defect == "quoted") script.Tag("[shop doll]").Quoted("1");
        else if (defect != "missing") script.Tag("[shop doll]").Int(defect switch
        {
            "negative" => -1,
            "large" => 3,
            _ => rank,
        });
        switch (defect)
        {
            case "nested": script.Tag("[/bonus]"); break;
            case "duplicate": script.Tag("[shop doll]").Int(rank); break;
            case "extra-operand": script.Int(1); break;
            case "action": script.Tag("[action type]").Quoted("[upgrade inventory]"); break;
            case "extension": script.Tag("[server card compound]"); break;
        }
        script.End();
        return new(builder);
    }

    [Fact]
    public void Each_supported_machine_reads_its_own_coin_and_ignores_event_machines()
    {
        using var archive = Vending();
        var source = new PvfVendingMachineDefinitionSource(archive.Provider, new(archive.Provider));
        Assert.Equal(2, source.Initialize());
        Assert.Equal(950001, source.GetRequired(1, 1).MaterialId);
        Assert.Equal(950003, source.GetRequired(3, 1).MaterialId);
        Assert.Throws<OpeningRejectedException>(() => source.GetRequired(2, 1));
        Assert.Throws<OpeningRejectedException>(() => source.GetRequired(1, 2));
        Assert.Throws<OpeningRejectedException>(() => source.GetRequired(3, 2));
    }

    [Theory]
    [InlineData("negative")]
    [InlineData("unknown")]
    [InlineData("wrong-type")]
    [InlineData("equipment")]
    [InlineData("action")]
    [InlineData("extension")]
    [InlineData("duplicate")]
    [InlineData("count")]
    [InlineData("missing")]
    [InlineData("unclosed")]
    [InlineData("wrong-first-group")]
    [InlineData("duplicate-group")]
    public void Unsupported_or_ambiguous_machine_costs_are_rejected_at_startup(string defect)
    {
        using var archive = Vending(defect);
        var source = new PvfVendingMachineDefinitionSource(archive.Provider, new(archive.Provider));
        Assert.Throws<InvalidDataException>(() => source.Initialize());
        Assert.Throws<InvalidOperationException>(() => source.GetRequired(1, 1));
    }

    private static Archive Vending(string? defect = null)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("etc", "vendingmachine.lst").Int(1).Quoted("ordinary.vm")
            .Int(2).Quoted("event.vm").Int(3).Quoted("advanced.vm").End();
        builder.AddScript("stackable", "stackable.lst").Int(950001).Quoted("a.stk").Int(950003).Quoted("b.stk").End();
        if (defect == "equipment") builder.AddScript("equipment", "equipment.lst").Int(950003).Quoted("same.equ").End();
        builder.AddScript("stackable", "a.stk").Tag("[stackable type]").Quoted("[material]").Int(0).End();
        var coin = builder.AddScript("stackable", "b.stk").Tag("[stackable type]")
            .Quoted(defect == "wrong-type" ? "[waste]" : "[material]").Int(0);
        if (defect == "action") coin.Tag("[action type]").Quoted("[upgrade cargo]");
        if (defect == "extension") coin.Tag("[server card compound]");
        coin.End();
        Machine("ordinary.vm", 950001);
        Machine("event.vm", 950003);
        Machine("advanced.vm", defect switch { "negative" => -1, "unknown" => 7454, _ => 950003 }, defect);
        return new(builder);

        void Machine(string path, int item, string? malformed = null)
        {
            var script = builder.AddScript("etc", path).Tag("[item group]").Tag("[group num]")
                .Int(malformed == "wrong-first-group" ? 2 : 1);
            if (malformed == "duplicate") script.Tag("[material]").Int(950001).Int(1);
            if (malformed != "missing") script.Tag("[material]").Int(item).Int(malformed == "count" ? 2 : 1);
            script.Tag("[output]").Int(123).Int(100).Int(5).Int(0).Tag("[/output]");
            if (malformed != "unclosed") script.Tag("[/item group]");
            if (path == "advanced.vm" && malformed is null or "duplicate-group" or "wrong-first-group")
                script.Tag("[item group]").Tag("[group num]").Int(malformed is null ? 2 : 1)
                    .Tag("[material]").Int(950001).Int(1).Tag("[output]").Int(321).Int(100).Int(1).Int(0)
                    .Tag("[/output]").Tag("[/item group]");
            script.End();
        }
    }

    private sealed class Archive : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"pvf-native-shop-{Guid.NewGuid():N}.pvf");
        internal PvfArchiveProvider Provider { get; }

        internal Archive(PvfArchiveBuilder builder)
        {
            File.WriteAllBytes(path, builder.Build());
            Provider = new(new PvfContentOptions { ArchivePath = path });
        }

        public void Dispose()
        {
            Provider.Dispose();
            File.Delete(path);
        }
    }
}
