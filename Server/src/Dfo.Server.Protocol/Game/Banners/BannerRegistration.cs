using System.Buffers.Binary;
using Dfo.Server.Abstractions.Banners;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Notifications;
using Dfo.Server.Data.Banners;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.SelectCharacter.Entry;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.Banners;

internal static class BannerRegistration
{
    internal static void AddBannerSlice(IServiceCollection services)
    {
        services.AddSessionEntryParticipant<BannerEntryParticipant>();
        services.AddNotificationHandler<BannerSettingsChanged, BannerRefreshHandler>();
        services.AddGameNotiMessageEncoder<BannerPolicyMessage, GameNotiStateSynchronizationEncoder<BannerPolicyMessage>>();
    }
}

internal sealed class BannerEntryParticipant(IBannerSettingsDomainService settings) : ISessionEntryParticipant
{
    public SessionEntrySlot Slot => SessionEntrySlots.BannerSettings;

    public async ValueTask EnterAsync(ISessionEntryContext context, CancellationToken cancellationToken)
    {
        var policy = await settings.CurrentAsync(cancellationToken);
        // A fresh installation uses the native default. No extra frames until a GM saves settings.
        if (policy.Revision > 0)
            await context.Frames.RegisterAsync(new BannerPolicyMessage(policy, Initial: true), cancellationToken);
    }
}

internal sealed class BannerRefreshHandler(ISelectedSessionDomainService sessions) : INotificationHandler<BannerSettingsChanged>
{
    public ValueTask<IReadOnlyList<IServerNetworkMessage>> ComposeAsync(NotificationRecipient recipient,
        BannerSettingsChanged notice, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<IServerNetworkMessage>>(
            recipient.ExpectedSession is { } session && session.ConnectionId == recipient.ConnectionId && sessions.IsInWorld(session)
                ? [new BannerPolicyMessage(notice.Settings, Initial: false)] : []);
}

// Private A21 presentation extension. Never substitute a policy for a real schedule record.
internal sealed record BannerPolicyMessage(BannerSettings Policy, bool Initial) : GameStateSynchronizationMessage, IGameNotiMessage
{
    internal override ushort Type => 0x033F;
    internal override byte[] EncodeBody()
    {
        var body = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(body, 0x524E4142); // BANR
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), Policy.EffectiveMask);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), 0x31494D47); // GMI1
        var revision = (uint)(Policy.Revision & 0x7fffffff);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), revision | (Initial ? 0x80000000u : 0));
        return body;
    }
}
