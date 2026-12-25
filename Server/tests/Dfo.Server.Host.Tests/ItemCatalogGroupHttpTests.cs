using System.Net.Http.Json;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Host.Tests;

public sealed class ItemCatalogGroupHttpTests
{
    [Dfo.Server.Testing.PvfFact]
    public async Task Item_details_group_like_the_search_row_they_came_from()
    {
        await using var host = await GmTestHost.StartAsync(realContent: true);
        await GmCeraHttpTests.Login(host);
        foreach (var name in new[] { "白金徽章 [强拳]", "白金徽章 [快速拔枪]", "白金徽章 [闪电之舞]", "辅助装备任务完成券" })
        {
            var page = (await host.Client.GetFromJsonAsync<ItemCatalogPage>(
                $"/api/gm/v1/mail/items?q={Uri.EscapeDataString(name)}&pageSize=50&groupByName=true"))!;
            Assert.NotEmpty(page.Items);
            Assert.False(page.HasMore);

            var rowKeys = new List<string?>();
            foreach (var row in page.Items)
            {
                var keys = new HashSet<string?>();
                foreach (var id in row.GroupItemIds!)
                    keys.Add((await host.Client.GetFromJsonAsync<ItemCatalogDetails>($"/api/gm/v1/mail/items/{id}"))!.GroupKey);
                rowKeys.Add(Assert.Single(keys));
            }
            Assert.DoesNotContain(null, rowKeys);
            Assert.Equal(rowKeys.Count, rowKeys.Distinct().Count());
        }
    }
}
