using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Content;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class CeraShopClientServiceTests
{
    [SkippableFact]
    public async Task A_different_offer_for_the_client_rename_template_keeps_purchase_and_holding_guards()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true, configure: services =>
            services.AddSingleton<ICeraShopDefinitionSource>(s =>
                new RenumberedCatalog(new PvfCeraShopDefinitionSource(s.GetRequiredService<PvfArchiveProvider>()))));
        var entry = CeraShopTestContent.Entry(RenumberedCatalog.NewOffer);
        var rules = shop.Host.Services.GetRequiredService<ICeraShopRuleService>();
        var gift = new CeraShopPurchaseInput(0, 1, 0, [entry]) { GiftRecipientName = "gift3"u8.ToArray() };
        Assert.Equal(CeraShopRejection.GiftDisallowed,
            (await rules.QuoteAsync(gift, 85, shop.Host.Clock.GetUtcNow(), 1, default)).Rejection);
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(entry, entry)).Rejection);
        Assert.Equal(100000, shop.Cera);
        var result = await shop.Buy(entry);
        Assert.True(result.Receipt is not null, result.Detail);
        Assert.Equal(1, shop.Host.Count(2682290));
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(CeraShopTestContent.Entry(100902))).Rejection);
        Assert.Equal(91200, shop.Cera);
    }

    [Theory]
    [InlineData(2682290)]
    [InlineData(2660239)]
    [InlineData(821)]
    public async Task A_client_service_cannot_be_sold_as_a_physical_or_malformed_offer(int item)
    {
        var content = new CeraShopTestContent();
        content.Add(120123, item, CeraShopItemKind.Service, 500);
        var rules = content.Rules();
        var input = CeraShopTestContent.Input(CeraShopTestContent.Entry(120123));
        var product = content.Products[120123] with { Category = "[premium]", NotStackableBuy = item == 821 };
        foreach (var malformed in new[]
        {
            product with { Category = "[item]" },
            product with { IsService = false },
            product with { Count = 2 },
            product with { Price = product.Price! with { Period = 1 } },
            product with { Premium = new(22, TimeSpan.FromDays(1)) },
        })
        {
            content.Products[120123] = malformed;
            var result = await rules.QuoteAsync(input, 85, CeraShopTestContent.Now, 1, default);
            Assert.Equal(CeraShopRejection.UnsupportedProduct, result.Rejection);
            Assert.Null(result.Quote);
        }
    }

    [Fact]
    public async Task A_reused_product_number_does_not_grant_a_rename_right()
    {
        var content = new CeraShopTestContent();
        content.Add(100902, 712345, CeraShopItemKind.Stackable, 25);
        var input = CeraShopTestContent.Input(CeraShopTestContent.Entry(100902));
        var result = await content.Rules().QuoteAsync(input, 85, CeraShopTestContent.Now, 1, default);
        Assert.NotNull(result.Quote);
        Assert.Equal(712345, Assert.Single(result.Quote.Grants).Item.ItemId);
    }

    private sealed class RenumberedCatalog(ICeraShopDefinitionSource source) : ICeraShopDefinitionSource
    {
        internal const int NewOffer = 910001;
        public int AvatarGiftType(int itemId) => source.AvatarGiftType(itemId);
        public ValueTask<CeraShopItemDefinition?> GetItemAsync(int itemId, CancellationToken ct) => source.GetItemAsync(itemId, ct);
        public async ValueTask<CeraShopProductDefinition?> GetProductAsync(int productId, CancellationToken ct)
        {
            if (productId != NewOffer) return await source.GetProductAsync(productId, ct);
            var offer = await source.GetProductAsync(100902, ct);
            return offer! with { ProductId = NewOffer, PurchaseRestriction = null, GiftDisallowed = false };
        }
    }
}
