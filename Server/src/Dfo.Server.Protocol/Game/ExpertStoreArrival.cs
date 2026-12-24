using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Data.World;

namespace Dfo.Server.Protocol.Game;

/// <summary>Project visible expert stores to the arriving session after its town roster.</summary>
internal sealed record ExpertStoreArrival(SelectedSessionIdentity Viewer) : INotification<ExpertStoreArrival>
{
    internal static async ValueTask PublishAsync(ICommandProjections projections, SelectedSessionIdentity viewer, CancellationToken ct) =>
        _ = await projections.ProjectAsync(new NotificationAudience.TheseSessions([viewer]), new ExpertStoreArrival(viewer), ct).ConfigureAwait(false);
}
