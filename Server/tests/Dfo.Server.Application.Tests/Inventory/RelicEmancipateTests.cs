using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game.UpgradeChronicle;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class RelicEmancipateTests
{
    private const int Legacy = 10149519, Magic = 10149529, LegacySword = 101030601, MagicSword = 101030330;
    private static readonly BusinessSlot Target = new(BusinessInventorySpace.CarriedEquipment, 0);

    [SkippableTheory]
    [InlineData(Legacy, LegacySword, 101030654, 0, 100, 272)]
    [InlineData(Magic, MagicSword, 101030654, 224, 43, 57)]
    [InlineData(Magic, 100050285, 100050653, 137, 26, 35)]
    [InlineData(Magic, 100310733, 100312265, 112, 22, 29)]
    public async Task Book_converts_in_place_spends_exact_costs_and_persists(int book, int source, int output,
        int shards, int crystal, int chip)
    {
        using var f = Create();
        var original = StackableItemCore.Create(1, source, 54321) with
        {
            Durability = source == 100310733 ? (ushort)0 : source == 100050285 ? (ushort)28 : (ushort)45,
            Attribute = 44, SealFlag = 1, AmplifyType = 2, AmplifyValue = 15, GenuineUpgrade = 7,
            EnchantCardId = 567, EnchantUpgradeCount = 1, Rune = 10, EmblemSocketCount = 2, EmblemId1 = 123,
            RandomOption0 = new(7, 40, 40), RandomOptionState = 1,
        };
        await f.SeedCore(9, original);
        var before = await Piece(f);
        await f.Seed(65, book, 2);
        await f.Seed(121, 3333, 500, 3);
        await f.Seed(122, 10099829, 500, 3);
        await f.Seed(123, 10149518, 500, 3);
        foreach (var soul in new[] { 10099774, 10099773, 10100116, 10100115 }) await f.SeedShared(soul, 500);
        var sequence = EffectRequestTransport.FreshSequence(f);
        await Send(f, book, source, sequence);
        await Send(f, book, source, sequence);
        Assert.True(EffectRequestTransport.IsStateReplay(f.Sender.Batches.Last()));
        var ack = Assert.Single(f.Sender.Messages.OfType<UpgradeChronicleResponse>());
        Assert.True(ack.Success);
        Assert.Equal(book == Legacy ? 4 : 8, ack.Debits!.Count);
        Assert.Equal(1, f.Count(book));
        Assert.Equal(500 - crystal, f.Count(3333));
        Assert.Equal(500 - chip, f.Count(10099829));
        Assert.Equal(500 - shards, f.Count(10149518));
        Assert.Equal(495, f.SharedCount(10099774));
        Assert.Equal(500 - (shards switch { 224 => 130, 137 => 79, 112 => 65, _ => 0 }), f.SharedCount(10100115));
        var expected = original with
        {
            ItemId = output, Rune = 0, SealFlag = 0, TradeRestriction = 1, Attribute = 10, GenuineUpgrade = 4,
            RandomOption0 = new(0, 0, 0), RandomOptionState = 0,
        };
        if (book == Magic) expected = expected with
        {
            Attribute = 0, GenuineUpgrade = 0, AmplifyType = 0, AmplifyValue = 0,
            EnchantCardId = 0, EnchantUpgradeCount = 0, EmblemId1 = 0, EmblemSocketCount = 0,
        };
        TestGameplay.Run(f.Services, () => f.Services.GetRequiredService<ICharacterContainerDomainService>().Clear(f.Session.CharacterId));
        f.Select(1);
        var after = await Piece(f);
        Assert.Equal(before.ItemUid, after.ItemUid);
        Assert.Equal(expected, after.Snapshot.ToCore());
    }

    [SkippableTheory]
    [InlineData(10149519, 0x11)]
    [InlineData(10149528, 0x11)]
    [InlineData(10149529, 0x16)]
    public async Task Wrong_family_level_or_missing_materials_spends_nothing(int ticket, int error)
    {
        using var f = Create();
        await f.Seed(65, ticket, 1);
        await f.SeedCore(9, StackableItemCore.Create(1, MagicSword, 54321) with { Durability = 45 });
        await f.SeedShared(10099774, 5);
        var original = await Piece(f);
        await Send(f, ticket, MagicSword);
        var ack = Assert.Single(f.Sender.Messages.OfType<UpgradeChronicleResponse>());
        Assert.False(ack.Success);
        Assert.Equal(error, ack.ErrorCode);
        Assert.Equal(1, f.Count(ticket));
        Assert.Equal(5, f.SharedCount(10099774));
        Assert.Equal(original.Snapshot, (await Piece(f)).Snapshot);
    }

    [Fact]
    public void Legacy_uses_separate_limits_and_rejects_missing_costs_or_ambiguous_matches()
    {
        var policy = new RelicEmancipatePolicy();
        var ticket = new EmancipateTicketDefinition(18) { ReinforcementCap = 9, AmplificationCap = 8, ForgingCap = 4 };
        var block = new EquipmentEmancipateDefinition(18, null, [new(3333, 1)], [new(101030654, 1)]);
        Assert.Null(policy.Select(ticket, [block, block]));
        Assert.Null(policy.Select(ticket, [block with { Inputs = [] }]));
        Assert.Null(policy.Select(new(18), [block]));
        var piece = new ItemSnapshot { Attribute = 12, GenuineUpgrade = 3 };
        Assert.Equal(9, policy.Retain(ticket, piece, piece).ReinforcementLevel);
        var amplified = piece with { AmplifyType = 1, AmplifyValue = 7 };
        Assert.Equal(8, policy.Retain(ticket, amplified, amplified).ReinforcementLevel);
        Assert.Equal(3, policy.Retain(ticket, piece, piece).GenuineUpgrade);
    }

    [SkippableFact]
    public async Task All_relic_mappings_resolve_the_expected_materials_and_output()
    {
        var path = Environment.GetEnvironmentVariable("DFO_RELIC_MANIFEST");
        Skip.If(string.IsNullOrEmpty(path), "Set DFO_RELIC_MANIFEST to an independent tab-separated equipment census.");
        using var f = Create();
        var rules = f.Services.GetRequiredService<IEquipmentEmancipateRuleService>();
        var sources = new HashSet<int>();
        var books = new HashSet<int>();
        var outputs = new HashSet<int>();
        var templates = f.Services.GetRequiredService<IEquipmentDefinitionSource>();
        foreach (var line in File.ReadLines(path!))
        {
            var row = line.Split('\t').Select(int.Parse).ToArray();
            Assert.True(sources.Add(row[1]));
            var piece = new ItemSnapshot { ItemId = row[1], Durability = 500, Attribute = 12, GenuineUpgrade = 7 };
            var result = await rules.DecideAsync(row[0], piece, default);
            Assert.True(result.Plan is not null, $"{row[0]} / {row[1]}: {result.Rejection}");
            Assert.Equal(row[2], result.Plan.OutputItemId);
            Assert.Equal(row.Skip(3), result.Plan.Inputs.SelectMany(x => new[] { x.ItemId, x.Count }));
            var kept = result.Plan.Retain(piece with { ItemId = row[2] });
            Assert.Equal(row[0] == Legacy ? 10 : 0, kept.ReinforcementLevel);
            Assert.Equal(row[0] == Legacy ? 4 : 0, kept.GenuineUpgrade);
            Assert.Equal(1, kept.TradeRestriction);
            var source = Assert.IsType<EquipmentDefinition>(await templates.GetForConversionAsync(row[1], default));
            var original = StackableItemCore.Create(1, row[1], 54321) with
            {
                Durability = source.MaxDurability ?? 0, Attribute = 12, GenuineUpgrade = 7,
            };
            await f.SeedCore(9, original);
            await f.Seed(65, row[0], 1);
            var slot = 121;
            foreach (var cost in result.Plan.Inputs)
            {
                if (AccountMaterialCatalog.ContainsItem(cost.ItemId)) await f.SeedShared(cost.ItemId, cost.Count);
                else await f.Seed(slot++, cost.ItemId, cost.Count, 3);
            }
            var before = await Piece(f);
            await Send(f, row[0], row[1]);
            var after = await Piece(f);
            Assert.Equal(row[2], after.ItemId);
            Assert.Equal(before.ItemUid, after.ItemUid);
            Assert.Equal(0, f.Count(row[0]));
            foreach (var cost in result.Plan.Inputs)
                Assert.Equal(0, AccountMaterialCatalog.ContainsItem(cost.ItemId) ? f.SharedCount(cost.ItemId) : f.Count(cost.ItemId));
            books.Add(row[0]);
            outputs.Add(row[2]);
        }
        Assert.Equal(11, books.Count);
        Assert.Equal(1688, sources.Count);
        Assert.Equal(787, outputs.Count);
    }

    [SkippableFact]
    public async Task Legacy_event_armor_preserves_restrictions_without_loosening_the_strict_reader()
    {
        using var f = Create();
        var templates = f.Services.GetRequiredService<IEquipmentDefinitionSource>();
        var item = Assert.IsType<EquipmentDefinition>(await templates.GetForConversionAsync(400070014, default));
        Assert.Contains("gift", item.ImpossibleContents);
        Assert.Contains("amplify upgrade", item.ImpossibleContents);
        await Assert.ThrowsAsync<InvalidDataException>(() => templates.GetEquipmentAsync(400070014, default).AsTask());
    }

    private static ShopFixture Create()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        var f = new ShopFixture(s => s.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>(), useArchive: true);
        f.SetLevel(86);
        return f;
    }

    private static ValueTask Send(ShopFixture f, int book, int piece, ushort? sequence = null) => EffectRequestTransport.Send(f,
        new UpgradeChronicleRequest(new GameMessageMetadata(1, 0x10F, 0, sequence ?? EffectRequestTransport.FreshSequence(f)),
            65, book, 9, piece, 0, -1, 65535));

    private static async Task<ItemReference> Piece(ShopFixture f) =>
        (await f.Services.GetRequiredService<IBusinessInventorySlotDomainService>().Get(f.Session.CharacterId, Target)
            .Container.GetAsync(Target.Index, default))!;
}
