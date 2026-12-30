using Dfo.Server.Data.Inventory;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Protocol.Game.QuestClearCoupon;
using Dfo.Server.Abstractions.Sessions;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.Beanstalk;

/// <summary>Action 0x83 settles a validated activity recipe or feeds the stalk.</summary>
internal sealed class MaterialCompoundCoupon(IActivityCompoundDomainService compound, ISelectedSessionDomainService sessions,
    ICommandProjections projections, IGameCommandOutbox outbox, TimeProvider clock, ILogger<MaterialCompoundCoupon> logger)
    : IQuestClearCouponAction
{
    /// <summary>The refusal a missing material shows on this action; any other failure stays silent.</summary>
    public byte RefusalCode(Exception failure) =>
        failure is OpeningRejectedException { Reason: OpeningRejection.MissingMaterial } ? (byte)0x16 : QuestClearCouponPayloadCodec.SilentFailure;

    public string Name => "MaterialCompound";
    public IReadOnlyCollection<uint> Actions => [0x83];

    public async ValueTask<QuestClearCouponSettlement> UseAsync(QuestClearCouponLine line, IEffectFootprintRecorder footprint,
        CancellationToken ct) =>
        await compound.UseAsync(line.Session, line.Source, clock.GetUtcNow(), footprint, ct).ConfigureAwait(false) switch
        {
            ActivityCompoundResult.Crafted crafted => new QuestClearCouponReceipt(crafted.Inventory),
            ActivityCompoundResult.Cultivated cultivated => new Fed(cultivated.Feed),
            _ => throw new InvalidOperationException("Unknown activity compound result."),
        };

    public async ValueTask<bool> ProjectAsync(QuestClearCouponLine line, QuestClearCouponSettlement settled, CancellationToken ct)
    {
        if (settled is QuestClearCouponReceipt crafted)
        {
            await line.CompleteAsync(projections, crafted.Inventory, [], ct).ConfigureAwait(false);
            return true;
        }
        var feed = ((Fed)settled).Result;
        if (!sessions.IsInWorld(line.Session)) return false;
        await outbox.RegisterBatchAsync(line.Dispatch.Connection,
            BeanstalkFeedProjection.Messages(line.Accepted, line.Request.SourceSlot, feed, clock.GetUtcNow()), ct).ConfigureAwait(false);
        logger.LogInformation("Beanstalk feed committed from inventory character={Character} slot={Slot} stage={Stage}",
            line.Session.CharacterId, line.Request.SourceSlot, feed.Stage);
        return true;
    }

    private sealed record Fed(BeanstalkFeedResult Result) : QuestClearCouponSettlement;
}
