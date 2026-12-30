using Dfo.Server.Abstractions.Banners;
using Dfo.Server.Data.Banners;
using Dfo.Server.Persistence.Database;

namespace Dfo.Server.Persistence.Banners;

internal sealed class SqliteBannerSettingsPersistence(SqliteDatabase database) : IBannerSettingsPersistence
{
    public async ValueTask AcquireWriteAsync(CancellationToken ct) =>
        _ = await database.ExecuteAsync("UPDATE banner_settings SET revision=revision WHERE 0;", _ => { }, ct);

    public ValueTask<BannerSettings?> ReadAsync(CancellationToken ct) => database.ReadFirstAsync(
        "SELECT revision,enabled,allowed_mask FROM banner_settings WHERE id=1;", _ => { },
        r => new BannerSettings(r.GetInt64(0), r.GetBoolean(1), r.GetInt32(2)), ct);

    public async ValueTask<bool> SaveAsync(BannerSettings next, CancellationToken ct) =>
        await database.ExecuteAsync("""
            INSERT INTO banner_settings(id,revision,enabled,allowed_mask)
            VALUES(1,@revision,@enabled,@mask)
            ON CONFLICT(id) DO UPDATE SET revision=@revision,enabled=@enabled,allowed_mask=@mask
            WHERE revision=@revision-1;
            """, p =>
        {
            p.AddWithValue("@revision", next.Revision);
            p.AddWithValue("@enabled", next.Enabled);
            p.AddWithValue("@mask", next.AllowedMask);
        }, ct) == 1;
}
