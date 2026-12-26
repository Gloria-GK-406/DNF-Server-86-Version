using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Mail;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Scheduling;
using Dfo.Server.Data.World;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Mail;
using Dfo.Server.Application.Scheduling;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Mail;

namespace Dfo.Server.Application.World;

internal sealed class PlayerDropDomainService(
    IDungeonRunGroundDropDomainService runs, IItemDomainStore items, IDomainTransactionAccessor transactions,
    ICharacterBusinessInventoryDomainService inventories, ICharacterDomainService characters,
    PlayerDropRuleService rules, IQuestProgressDomainService quests,
    ICharacterCarriedGoldTable gold, ICarriedGoldRuleService limits,
    IMailboxDomainService mailbox, MailItemTransfers transfers) : IPlayerDropDomainService, IPlayerDropRecovery
{
    private IPlayerDropCustody Custody => (IPlayerDropCustody)items.SessionIn(
        transactions.Current ?? throw new InvalidOperationException("Floor custody requires a transaction."));

    public async ValueTask<PlayerDropReceipt?> DropAsync(SelectedSessionIdentity actor, BusinessSlot? slot,
        int count, ushort sequence, ushort x, ushort y, ushort sourceSlot, CancellationToken ct)
    {
        var id = actor.CharacterId;
        var run = runs.Find(id);
        if (count <= 0 || run is null || run.Layout.IsPractice || run.IsSettled || !run.ReadyParticipants.Contains(id)
            || run.DeadParticipants.Contains(id) || runs is not IPlayerFloor floor) return null;
        IBusinessItemContainer? container = null;
        ItemReference? item = null;
        if (slot is { } source)
        {
            if (source.Index < 0 || source.Space is not (BusinessInventorySpace.QuickSlot
                or BusinessInventorySpace.CarriedEquipment or BusinessInventorySpace.Material
                or BusinessInventorySpace.Consumable or BusinessInventorySpace.ExpertMaterial)) return null;
            container = inventories.GetPersistentStore(new(InventoryOwnerType.Character, id.Value),
                BusinessInventoryOwnership.StoreOf(source.Space)).FindContainer(source.Space);
            if (container is null) return null;
            item = await container.GetAsync(source.Index, ct).ConfigureAwait(false);
            if (item is null || !await rules.AllowedAsync(item.Snapshot, count, ct).ConfigureAwait(false)) return null;
        }
        else if (await characters.Get(id).GoldAsync(ct).ConfigureAwait(false) < count) return null;

        var key = new PlayerDropKey(Guid.NewGuid(), run.RunId, id);
        var draft = new DungeonGroundItemDraft(item?.ItemId ?? 0, count, item?.Core.Durability ?? 0,
            item is { IsPile: false }, DungeonGroundItemSource.FromPlayer() with
            {
                CustodyId = key.Id,
                Display = new(actor.WireUserId, x, y, sourceSlot,
                    item is null ? null : (item.Snapshot with { Count = count }).ToCore())
            },
            Kind: item is null ? DropItemKind.Gold : item.IsPile ? DropItemKind.Stackable : DropItemKind.Equipment,
            OwnerCharacterId: id);
        var number = floor.Reserve(id, run, draft, actor.ConnectionId, sequence);
        if (number is null) return null;
        ItemRecord? record = null;
        if (item is not null)
            record = await container!.TakeAsync(item, count, ct).ConfigureAwait(false);
        else if (await characters.Get(id).TrySpendGoldAsync(count, ct).ConfigureAwait(false) is null)
            throw new InvalidOperationException("The gold balance changed while reserving a drop.");
        await Custody.HoldAsync(key, record, count, ct).ConfigureAwait(false);
        await quests.ReportAsync(actor.AccountId, id, [new QuestHoldingsChanged()], ct).ConfigureAwait(false);
        return new(run.RunId, run.RoomVersion, number.Value, record?.Snapshot);
    }

    public async ValueTask<BusinessSlot?> RestoreAsync(PlayerDropKey key, DungeonGroundItem piece, CancellationToken ct)
    {
        var record = await Custody.TakeDropAsync(key, piece.ItemId, piece.Count, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Expected an item.");
        var target = await transfers.ReceiveOneAsync(key.Owner, record, ct).ConfigureAwait(false);
        if (target is null) await Custody.HoldAsync(key, record, record.Count, ct).ConfigureAwait(false);
        return target;
    }

    public async ValueTask<int?> RecoverGoldAsync(PlayerDropKey key, int count, CancellationToken ct)
    {
        var balance = await gold.FindAsync(key.Owner, ct).ConfigureAwait(false);
        if (balance is null || (long)balance.Carried + count > limits.CarryLimitFor(balance.Level, balance.StoredCarryLimit))
            return null;
        var total = await characters.Get(key.Owner).AddGoldAsync(count, ct).ConfigureAwait(false);
        if (total != balance.Carried + count) throw new InvalidOperationException("Gold changed during pickup.");
        await Custody.TakeDropAsync(key, 0, count, ct).ConfigureAwait(false);
        return total;
    }

    public async ValueTask<int> ReturnAsync(CancellationToken ct)
    {
        var custody = Custody;
        var sent = 0;
        foreach (var (key, itemId, count) in await custody.ListDropsAsync(ct).ConfigureAwait(false))
        {
            if (runs.Find(key.Owner)?.RunId == key.Run) continue;
            var record = await custody.TakeDropAsync(key, itemId, count, ct).ConfigureAwait(false);
            var builder = MailBuilder.FromSystem(key.Owner).WithText("\u5730\u4e0b\u57ce", "\u672a\u62fe\u53d6\u7684\u7269\u54c1\u5df2\u8fd4\u8fd8");
            if (record is null) builder.AddGold(count);
            else if (record.IsPile) builder.AddStackable(itemId, count);
            else builder.AddEquipment(record.ItemUid!.Value);
            var mail = builder.Build();
            var attachment = record is null ? new PreparedMailAttachment(mail.Attachments[0])
                : new PreparedMailAttachment(mail.Attachments[0], [record]);
            await mailbox.SendPreparedAsync(mail, [attachment], ct).ConfigureAwait(false);
            if (++sent == 32) break;
        }
        return sent;
    }
}

internal sealed class PlayerDropReturnTask(PlayerDropDomainService drops, ICommandWorkUnits units) : IScheduledGameplayTask
{
    public async ValueTask<ScheduledTaskBusinessResult> RunAsync(CommandExecutionContext execution,
        ScheduledTaskContext scheduled, CancellationToken ct)
    {
        var failure = await units.AttemptAsync(execution, new("player-drop.return", []),
            drops.ReturnAsync, ct).ConfigureAwait(false);
        return ScheduledTaskBusinessResult.Handled(execution, "Dungeon return failed.", failure is null ? [] : [failure]);
    }
}

internal sealed class PlayerDropRuleService(IMailItemDefinitionSource definitions, IItemCatalogRuleService catalog)
{
    public async ValueTask<bool> AllowedAsync(ItemSnapshot item, int count, CancellationToken ct)
    {
        if (item.Count < count || item.EquipmentLockId != 0 || item.IsMirror || item.TradeRestriction != 0
            || item.AvatarDetail is not null || item.CreatureDetail is not null
            || !item.IsPile && (count != 1 || !item.Type.HasFlag(ItemTraits.Equipment))) return false;
        var definition = await definitions.GetAsync(item.ItemId, ct).ConfigureAwait(false);
        if (definition?.AttachType is not (MailItemAttachType.Free or MailItemAttachType.SealingTrade)
            && !(definition?.AttachType == MailItemAttachType.Sealing && !item.IsPile)) return false;
        ItemCatalogDefinition data;
        try { data = await catalog.DefinitionAsync(item.ItemId, ct).ConfigureAwait(false); }
        catch (KeyNotFoundException) { return false; }
        catch (ArgumentException) { return false; }
        return item.LegacyKind == data.Placement.ItemKind && item.Type == data.Placement.Traits
            && item.IsPile == (data.Placement.WorldClass == ItemWorldClass.Interchangeable)
            && data.Entry.Rarity is not > 2 && data.Placement.Destination.Space != BusinessInventorySpace.SharedMaterial
            && data.Entry.EquipmentType?.Contains("title", StringComparison.OrdinalIgnoreCase) != true;
    }
}
