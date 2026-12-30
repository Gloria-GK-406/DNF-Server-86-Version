namespace Dfo.Server.Data.Banners;

// Bit assignments are shared with A21. Append only, independently of the GM display order.
public sealed record BannerSettings(long Revision, bool Enabled, int AllowedMask)
{
    public const int All = 0x7ff;
    public int EffectiveMask => Enabled ? AllowedMask : 0;
}

public sealed record BannerChange(long? Revision, string? Key, bool? Enabled);
public sealed record BannerOption(string Key, string Name, string Group, string Condition, bool Enabled);
public sealed record BannerSettingsView(long Revision, bool Enabled, IReadOnlyList<BannerOption> Items);
public sealed class BannerConflictException() : Exception("横幅设置已被其他管理员修改，请刷新后重试。");
