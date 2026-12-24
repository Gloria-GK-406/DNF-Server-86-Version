using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Data.Guilds;

namespace Dfo.Server.Protocol.Game;

/// <summary>
/// Endpoint-level notification contract for refreshing a guild reviewer's A21 application list
/// (<c>CMD 0x0160</c>) and optionally announcing a new application without cross-slice coupling.
/// </summary>
internal sealed record GuildApplicationQueueChanged(
    IReadOnlyList<GuildApplicationEntry> Entries,
    string? Notice = null) : INotification<GuildApplicationQueueChanged>;
