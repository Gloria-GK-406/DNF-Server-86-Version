using Dfo.Server.HttpApi;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dfo.Server.Application.Administration;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Administration;
using Dfo.Server.Data.Banners;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
namespace Dfo.Server.GmWeb;

internal static class GmBannersEndpoints
{
    private const string Prefix = "/api/gm/v1/banner-settings";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    internal static void Map(RouteGroupBuilder group)
    {
        var permission = new GmRequiredPermission(GmPermission.All);
        Map("GET", "", HttpRouteOperation.Banners, (HttpContext c) => new QueryGmBannersCommand(Secret(c)));
        Map("POST", "", HttpRouteOperation.BannersChange, async (HttpContext c) => new ChangeGmBannersCommand(Secret(c), await Read(c)));
        void Map(string method, string path, HttpRouteOperation operation, Delegate parser) => GmRouteMapping.Map(group, method, Prefix + path, operation, parser, permission, GmFailurePolicy.Configuration);
    }
    private static string Secret(HttpContext c) => c.Request.Cookies[GmAccessBoundary.SessionCookie]!;
    private static async Task<BannerChange> Read(HttpContext c)
    {
        if (!c.Request.HasJsonContentType() || c.Request.ContentLength is > 32768) throw new ArgumentException("横幅请求必须为 JSON，且不超过 32 KiB。");
        if (c.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 32768;
        return await c.Request.ReadFromJsonAsync<BannerChange>(Json, c.RequestAborted) ?? throw new ArgumentException("横幅字段缺失。");
    }
}
