using Dfo.Server.Abstractions.Administration;
using Dfo.Server.Abstractions.Banners;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Administration;
using Dfo.Server.Data.Banners;

namespace Dfo.Server.Application.Administration;

internal sealed class BannerSettingsDomainService(IGmAccessDomainService access, IGmAuditDomainService audit,
    IBannerSettingsPersistence store, TimeProvider clock, IEventService events)
    : IBannerSettingsDomainService
{
    private sealed record Entry(int Bit, string Key, string Name, string Group, string Condition);
    private static readonly Entry[] Entries =
    [
        new(0, "southern-valley", "南部溪谷", "event", "仅显示「开放中」横幅"),
        new(1, "cow-paradise", "牛头怪乐园", "event", "仅显示「开放中」横幅"),
        new(2, "lord-tower", "领主之塔", "event", "仅显示「开放中」横幅"),
        new(3, "guardian-altar", "守护者祭坛", "event", "仅显示「开放中」横幅"),
        new(4, "hot-deal", "限时特卖", "event", "特卖进行中，显示城镇标题"),
        new(5, "premium-22", "霸王之契约", "premium", "契约有效期内"),
        new(6, "premium-27", "达人之契约", "premium", "契约有效期内"),
        new(7, "premium-33", "遗忘之契约", "premium", "契约有效期内"),
        new(8, "premium-84", "成长之契约", "premium", "契约有效期内"),
        new(9, "premium-97", "晶之契约", "premium", "契约有效期内"),
        new(10, "premium-56", "黑钻奖励", "premium", "会员有效期内，随契约页展示")
    ];

    public async ValueTask<BannerSettings> CurrentAsync(CancellationToken ct) =>
        await store.ReadAsync(ct) ?? new BannerSettings(0, true, BannerSettings.All);

    private async ValueTask<GmIdentity> AuthorizeAsync(string secret, CancellationToken ct)
    {
        var actor = await access.IdentifyAsync(secret, ct) ?? throw new GmMailException(GmMailRefusal.Unauthorized, "会话已失效。");
        if (!actor.Permissions.HasFlag(GmPermission.All))
            throw new GmMailException(GmMailRefusal.Forbidden, "仅全权限管理员可管理横幅。");
        return actor;
    }

    private static BannerSettingsView View(BannerSettings settings) => new(settings.Revision, settings.Enabled,
        Entries.Select(e => new BannerOption(e.Key, e.Name, e.Group, e.Condition,
            (settings.AllowedMask & (1 << e.Bit)) != 0)).ToArray());

    public async ValueTask<BannerSettingsView> ReadAsync(string secret, CancellationToken ct)
    {
        await AuthorizeAsync(secret, ct);
        return View(await CurrentAsync(ct));
    }

    public async ValueTask<BannerSettingsView> ChangeAsync(string secret, BannerChange change, CancellationToken ct)
    {
        await store.AcquireWriteAsync(ct);
        var actor = await AuthorizeAsync(secret, ct);
        var entry = Entries.SingleOrDefault(e => e.Key == change.Key);
        if (change.Revision is null or < 0 || change.Enabled is not bool enabled || (entry is null && change.Key != "master"))
            throw new ArgumentException("请提供有效的版本号、横幅和开关状态。");
        var current = await CurrentAsync(ct);
        if (change.Revision != current.Revision) throw new BannerConflictException();
        var next = entry is null ? current with { Enabled = enabled } :
            current with { AllowedMask = enabled ? current.AllowedMask | (1 << entry.Bit) : current.AllowedMask & ~(1 << entry.Bit) };
        if (next == current) return View(current);
        next = next with { Revision = checked(current.Revision + 1) };
        if (!await store.SaveAsync(next, ct)) throw new BannerConflictException();
        await audit.AppendAsync(new(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), "ChangeBannerSettings",
            actor.Id, actor.LoginName, entry?.Name ?? "横幅总开关", "Succeeded",
            $"{(enabled ? "允许" : "禁止")}显示，版本 {next.Revision}"), ct);
        if (next.EffectiveMask != current.EffectiveMask)
            await events.EnqueueAsync(new BannerSettingsSaved(next), ct);
        return View(next);
    }
}

internal sealed class BannerSettingsSubscriber(IEventService events, ISelectedSessionSnapshotQuery online)
    : IDomainEventSubscriber<BannerSettingsSaved>
{
    public async ValueTask HandleAsync(DomainEventEnvelope<BannerSettingsSaved> message, CancellationToken ct) =>
        await events.ProjectAsync(new NotificationAudience.TheseSessions(online.Snapshot()),
            new BannerSettingsChanged(message.Payload.Settings), ct);
}
