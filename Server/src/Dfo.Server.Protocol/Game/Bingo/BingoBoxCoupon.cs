using Dfo.Server.Data.Inventory;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Protocol.Game.QuestClearCoupon;

namespace Dfo.Server.Protocol.Game.Bingo;

/// <summary>Stackable action 55 opens a native Bingo box.</summary>
internal sealed class BingoBoxCoupon(IBingoNativeDomainService bingo, IBusinessInventorySlotDomainService slots,
    ICommandProjections projections) : IQuestClearCouponAction
{
    internal const uint Action = 55;

    public string Name => "BingoBox";
    public IReadOnlyCollection<uint> Actions => [Action];

    public async ValueTask<QuestClearCouponSettlement> UseAsync(QuestClearCouponLine line, IEffectFootprintRecorder footprint,
        CancellationToken ct)
    {
        // The native box service checks eligibility for this action and the board button alike.
        var slot = line.Source;
        if (!slot.Space.IsCarriedItemSpace() || slots.Find(line.Session.CharacterId, slot) is not { } bound
            || await bound.Container.GetAsync(slot.Index, ct).ConfigureAwait(false) is not { } source)
            throw new OpeningRejectedException(OpeningRejection.WrongItem, "Missing Bingo box.");
        var used = await bingo.TryOpenBoxAsync(line.Session, slot, source, footprint, ct).ConfigureAwait(false);
        if (used?.Outcome is not BingoBoxOpened { Result: { Inventory: not null } opened })
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Native Bingo cube use was rejected.");
        return new Opened(opened);
    }

    public async ValueTask<bool> ProjectAsync(QuestClearCouponLine line, QuestClearCouponSettlement settled, CancellationToken ct)
    {
        var opened = ((Opened)settled).Result;
        await line.CompleteAsync(projections, opened.Inventory!, BingoNativeFrames.Opened(opened), ct).ConfigureAwait(false);
        return true;
    }

    private sealed record Opened(BingoNativeResult Result) : QuestClearCouponSettlement;
}
