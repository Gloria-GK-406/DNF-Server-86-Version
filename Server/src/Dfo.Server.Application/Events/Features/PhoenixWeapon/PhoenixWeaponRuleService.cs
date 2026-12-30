using System.Text.Json;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Events;

public sealed class PhoenixWeaponRuleService(IPhoenixWeaponDefinitionSource definitions, IItemPlacementRuleService items,
    IPackageOpeningDefinitionSource packages, IDungeonDefinitionSource dungeons,
    IGrowthEquipmentDefinitionSource growth, IItemUseRuleService itemUse)
{
    private const int ClaimLevel = 20;
    private const int ClearsPerReinforcement = 3;
    internal const int DailyLimit = 15;
    private const int MaxClears = 99;
    private volatile bool verified;

    internal static JsonElement DefaultParameters => JsonSerializer.SerializeToElement(new { permanentClears = MaxClears });

    internal JsonElement ConfigureParameters(JsonElement? submitted)
    {
        if (submitted is null) return DefaultParameters;
        if (submitted is not { ValueKind: JsonValueKind.Object } value
            || value.EnumerateObject().ToArray() is not [{ Name: "permanentClears", Value: var clears }]
            || clears.ValueKind != JsonValueKind.Number || !clears.TryGetInt32(out var threshold)
            || threshold is < ClearsPerReinforcement or > MaxClears)
            throw new ArgumentException("永久化所需通关数必须为 3 到 99 之间的整数。");
        return JsonSerializer.SerializeToElement(new { permanentClears = threshold });
    }

    internal int PermanentClearThreshold(EventConfiguration configuration) =>
        configuration.Parameters?.GetProperty("permanentClears").GetInt32() ?? MaxClears;

    internal bool CanMakePermanent(EventConfiguration configuration, PhoenixWeaponProgress progress) =>
        !progress.Permanent && progress.Clears >= PermanentClearThreshold(configuration);

    internal async ValueTask<int?> ExchangeBoxAsync(PhoenixWeaponProgress progress, ItemSnapshot weapon,
        byte job, byte level, CancellationToken ct)
    {
        if (progress is not { Permanent: true, Exchanged: false }
            || definitions.ReadEquipment()?.Exchange is not { } exchange
            || weapon.ReinforcementLevel != exchange.RequiredLevel) return null;

        // The global content check cannot authorize sacrificing this owner's permanent weapon.
        return await ActivityWeaponBoxUse.CanOpenAsync(itemUse, exchange.RequiemBox, ct, (job, level))
            .ConfigureAwait(false) ? exchange.RequiemBox : null;
    }

    internal bool CanProgress(int level) => level >= ClaimLevel;

    internal bool CountsTowardProgress(DungeonClearSettled clear) =>
        CanProgress(clear.SettlementLevel) && clear is { IsOrdinaryClear: true, ConsumesFatigue: true, Participated: true };

    internal bool CanRecordClear(int dailyClears) => dailyClears < DailyLimit;

    internal PhoenixWeaponProgress RecordClear(PhoenixWeaponProgress progress, int day, int dailyClears) =>
        progress with { Clears = Math.Min(progress.Clears + 1, MaxClears), Day = day, DailyClears = dailyClears + 1 };

    internal bool HandlesStarterBox(int itemId) => definitions.ReadEquipment()?.StarterBoxes.Contains(itemId) == true;
    internal int? StarterBox => definitions.ReadEquipment()?.StarterBoxes is [var id] ? id : null;
    internal int? PermanentTemplate(int temporaryTemplate) =>
        definitions.ReadEquipment()?.WeaponPairs.TryGetValue(temporaryTemplate, out var target) == true ? target : null;

    internal bool IsRegistered(ItemSnapshot item, PhoenixWeaponProgress progress, DateTimeOffset now) =>
        item.ItemUid == progress.WeaponIdentity && !item.IsMirror
        && PermanentTemplate(progress.TemporaryTemplate) is { } permanent
        && item.ItemId == (progress.Permanent ? permanent : progress.TemporaryTemplate)
        && (progress.Permanent ? item.Lifetime.IsPermanent
            : !item.Lifetime.IsPermanent && item.Lifetime.Deadline > now.ToUnixTimeSeconds());

    internal bool ReachedUpgradeReward(PhoenixLevelReward reward, int reinforcement) => reinforcement >= reward.RequiredLevel;

    internal async ValueTask<PhoenixLevelReward?> FindLevelRewardAsync(int tier, byte level, CancellationToken ct)
    {
        var rewards = definitions.ReadLevels();
        if (tier < 0 || tier >= rewards.Count || level < rewards[tier].RequiredLevel) return null;
        var reward = rewards[tier];
        return await items.PlacementForAsync(reward.ItemId, ct).ConfigureAwait(false) is not null ? reward : null;
    }

    internal PhoenixLevelReward? UpgradeReward() => definitions.ReadUpgradeReward();
    internal int? PermanentVoucher() => definitions.ReadPermanentVoucher();

    internal async ValueTask<PhoenixClearReward?> FindClearRewardAsync(int tier, int clears, CancellationToken ct)
    {
        var rewards = definitions.ReadClearRewards();
        if (tier < 0 || tier >= rewards.Count || clears < rewards[tier].RequiredClears) return null;
        var reward = rewards[tier];
        return await items.PlacementForAsync(reward.ItemId, ct).ConfigureAwait(false) is not null ? reward : null;
    }

    internal async ValueTask<PhoenixLevelReward?> FindDeliverableUpgradeRewardAsync(CancellationToken ct) =>
        UpgradeReward() is { } reward && await items.PlacementForAsync(reward.ItemId, ct).ConfigureAwait(false) is not null
            ? reward : null;

    internal async ValueTask<bool> IsRecommendedAsync(int dungeonId, int level, CancellationToken ct) =>
        await dungeons.GetAsync(dungeonId, ct).ConfigureAwait(false) is { } dungeon
        && DungeonRecommendation.IsRecommended(dungeon, level);

    internal async ValueTask<ManagedEventAvailability> CheckWeaponContentAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (verified) return new(null);
        try
        {
            if (definitions.ReadEquipment() is not
                    { StarterBoxes: [var starter], Exchange: { } exchange, WeaponPairs: { Count: > 0 } pairs }
                || await SelectionAsync(starter, ct).ConfigureAwait(false) is not
                    { RequiredActivity: OpeningPackageActivity.PhoenixWeapon } box)
                return new("当前内容缺少可开启的凤凰武器自选礼盒。");
            var choices = box.Categories.SelectMany(category => category.Rewards).ToArray();
            if (choices.Any(reward => reward.Count != 1) || !pairs.Keys.ToHashSet().SetEquals(choices.Select(reward => reward.ItemId)))
                return new("凤凰武器自选礼盒与本期临时武器清单不一致。");
            foreach (var template in pairs.Keys.Concat(pairs.Values))
            {
                if (await items.PlacementForAsync(template, ct).ConfigureAwait(false) is not
                    { WorldClass: ItemWorldClass.Equipment, Lifetime.IsLimited: false }
                    || await items.WornSlotForAsync(template, ct).ConfigureAwait(false) != EquipmentGrowthDomainService.WeaponSlot)
                    return new("当前内容缺少可用的凤凰武器模板。");
            }
            if (HandlesStarterBox(exchange.RequiemBox)
                || await SelectionAsync(exchange.RequiemBox, ct).ConfigureAwait(false) is not
                    { RequiredActivity: OpeningPackageActivity.None } rewardBox
                || !await HasRequiemWeaponsAsync(rewardBox, ct).ConfigureAwait(false))
                return new("当前内容缺少可开启的 +12 镇魂武器礼盒。");
            verified = true;
            return new(null);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new($"无法读取凤凰武器活动内容。{error.Message}");
        }
    }

    private async ValueTask<bool> HasRequiemWeaponsAsync(OpeningPackageDefinition box, CancellationToken ct)
    {
        var weapons = new HashSet<int>();
        foreach (var reward in box.Categories.SelectMany(category => category.Rewards))
        {
            // A template can occur in several job categories. Check every row before sharing its template lookup.
            if (reward is not { ItemId: > 0, Count: 1, Upgrade: 12, Ability: 0, PeriodDays: 0 }) return false;
            if (!weapons.Add(reward.ItemId)) continue;
            if (await packages.GetRewardAsync(reward.ItemId, ct).ConfigureAwait(false) is not
                {
                    Supported: true, IsService: false, ExpandsWhenGranted: false, PremiumType: 0,
                    DefaultPeriodDays: 0, AbsoluteExpiration: 0,
                    Placement: { ItemKind: 1, WorldClass: ItemWorldClass.Equipment, Lifetime.IsLimited: false,
                        Destination.Space: BusinessInventorySpace.CarriedEquipment },
                } item || item.ItemId != reward.ItemId
                || await items.WornSlotForAsync(reward.ItemId, ct).ConfigureAwait(false) != EquipmentGrowthDomainService.WeaponSlot)
                return false;
        }
        return weapons.Count > 0;
    }

    private async ValueTask<OpeningPackageDefinition?> SelectionAsync(int itemId, CancellationToken ct) =>
        // The growth EVT can claim an unmarked selection. Its participant requires a season deadline.
        growth.Read()?.ReservedBoxes.Contains(itemId) != true
        && await ActivityWeaponBoxUse.CanOpenAsync(itemUse, itemId, ct).ConfigureAwait(false)
        && await items.PlacementForAsync(itemId, ct).ConfigureAwait(false) is
            { WorldClass: ItemWorldClass.Interchangeable, Lifetime.IsLimited: false }
        && await packages.GetAsync(itemId, ct).ConfigureAwait(false) is
        {
            Kind: OpeningPackageKind.Selection, SelectionCount: 1, SourceCount: 1, Diagnostics.IsEmpty: true,
            FixedRewards.IsEmpty: true, Pools.IsEmpty: true, MaterialCount: 0, GoldCost: 0, PurchaseSelectionGroups: 0,
        } box ? box : null;
}
