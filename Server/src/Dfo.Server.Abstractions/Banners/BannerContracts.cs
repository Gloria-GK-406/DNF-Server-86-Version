using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Data.Banners;

namespace Dfo.Server.Abstractions.Banners;

public interface IBannerSettingsPersistence
{
    ValueTask AcquireWriteAsync(CancellationToken ct);
    ValueTask<BannerSettings?> ReadAsync(CancellationToken ct);
    ValueTask<bool> SaveAsync(BannerSettings next, CancellationToken ct);
}

public interface IBannerSettingsDomainService
{
    ValueTask<BannerSettings> CurrentAsync(CancellationToken ct);
    ValueTask<BannerSettingsView> ReadAsync(string secret, CancellationToken ct);
    ValueTask<BannerSettingsView> ChangeAsync(string secret, BannerChange change, CancellationToken ct);
}

public sealed record BannerSettingsSaved(BannerSettings Settings) : IDomainEvent;
public sealed record BannerSettingsChanged(BannerSettings Settings) : INotification<BannerSettingsChanged>;
