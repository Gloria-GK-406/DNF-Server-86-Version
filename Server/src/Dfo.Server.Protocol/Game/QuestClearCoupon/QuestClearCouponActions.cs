using System.Collections.Frozen;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.QuestClearCoupon;

/// <summary>One accepted stackable action request, as a registered action owner sees it.</summary>
internal sealed record QuestClearCouponLine(CommandExecutionContext Execution, NetworkDispatchContext Dispatch,
    QuestClearCouponRequest Request, SelectedSessionRecipient Recipient)
{
    public SelectedSessionIdentity Session => Recipient.Session;

    public BusinessSlot Source => OpeningWireSlots.FromMain(Request.SourceSlot);

    /// <summary>The success reply that answers this request.</summary>
    public QuestClearCouponResponse Accepted => new(true, Request.SourceSlot, Request.Container) { Action = Request.Action };

    /// <summary>The settled receipt behind the success reply, then the owner's own frames.</summary>
    public OpeningCompleted Completed(OpeningInventoryReceipt receipt, IReadOnlyList<IServerNetworkMessage>? following = null) =>
        new(receipt, [Accepted], FollowingMessages: following ?? []);

    /// <summary>Projects <see cref="Completed"/> to this request's own session.</summary>
    public async ValueTask CompleteAsync(ICommandProjections projections, OpeningInventoryReceipt receipt,
        IReadOnlyList<IServerNetworkMessage>? following, CancellationToken ct) =>
        await projections.ProjectAsync(new NotificationAudience.TheseSessions([Session]), Completed(receipt, following), ct)
            .ConfigureAwait(false);
}

/// <summary>What an action owner settled inside the command's write unit, carried to its own projection.</summary>
internal abstract record QuestClearCouponSettlement;

/// <summary>A settlement that is only the inventory receipt.</summary>
internal sealed record QuestClearCouponReceipt(OpeningInventoryReceipt Inventory) : QuestClearCouponSettlement;

/// <summary>A feature that owns what one or more stackable action codes do.</summary>
/// <remarks>
/// The action code names the owner. The domain resolves the selected item's declaration inside
/// the write unit. The registration test rejects code collisions with the command's own branches.
/// </remarks>
internal interface IQuestClearCouponAction
{
    /// <summary>The name of the action's write unit and log lines.</summary>
    string Name { get; }

    IReadOnlyCollection<uint> Actions { get; }

    bool RefreshItemUsage => false;

    /// <summary>Whether the two operand fields are well formed for this owner's codes; anything else is refused before the session is read.</summary>
    bool AcceptsOperands(uint reserved2, uint reserved3) => reserved2 == 0 && reserved3 == 0;

    /// <summary>The error code the refusal carries when the write unit failed.</summary>
    byte RefusalCode(Exception failure) => QuestClearCouponPayloadCodec.SilentFailure;

    /// <summary>Settles the action inside the command's write unit.</summary>
    ValueTask<QuestClearCouponSettlement> UseAsync(QuestClearCouponLine line, IEffectFootprintRecorder footprint, CancellationToken ct);

    /// <summary>Replies to a committed settlement; false when the reply could not be made.</summary>
    ValueTask<bool> ProjectAsync(QuestClearCouponLine line, QuestClearCouponSettlement settled, CancellationToken ct);
}

/// <summary>The action-code table of <see cref="IQuestClearCouponAction"/>.</summary>
internal sealed class QuestClearCouponActions
{
    private readonly FrozenDictionary<uint, IQuestClearCouponAction> byAction;

    public QuestClearCouponActions(IEnumerable<IQuestClearCouponAction> owners)
    {
        var actions = new Dictionary<uint, IQuestClearCouponAction>();
        foreach (var owner in owners)
            foreach (var action in owner.Actions)
                if (!actions.TryAdd(action, owner))
                    throw new InvalidOperationException(
                        $"Stackable action {action} is owned by both {actions[action].Name} and {owner.Name}.");
        byAction = actions.ToFrozenDictionary();
    }

    public IQuestClearCouponAction? OwnerOf(uint action) => byAction.GetValueOrDefault(action);

    public IEnumerable<uint> RegisteredActions => byAction.Keys;
}

internal static class QuestClearCouponActionRegistration
{
    internal static IServiceCollection AddQuestClearCouponAction<TOwner>(this IServiceCollection services)
        where TOwner : class, IQuestClearCouponAction
    {
        services.AddScoped<IQuestClearCouponAction, TOwner>();
        return services;
    }
}
