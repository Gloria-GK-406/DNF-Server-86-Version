using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.DomainEvents;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dfo.Server.Application.Events;

public sealed class GrowthEquipmentEvent : IManagedEventDeclaration,
    IManagedEventActivationCheck, IManagedEventConfigurationConstraint, IManagedEventParameters
{
    public const string ScoreRefreshKind = "score";

    private readonly GrowthEquipmentRuleService rules;
    private readonly IGrowthEquipmentPersistence progress;

    public GrowthEquipmentEvent(GrowthEquipmentRuleService rules, IGrowthEquipmentPersistence progress)
        => (this.rules, this.progress) = (rules, progress);

    public static ManagedEventDefinition Definition { get; } = new(2105, "growth-equipment",
        new(0, "initial", false, "灵跃武器活动", "灵跃武器",
            "每个账号每期可通过邮件领取一次灵跃武器自选礼盒。积攒灵跃点数后，可兑换通过邮件发放的强化券和时限变更券。",
            "", "", null, null) { Parameters = JsonSerializer.SerializeToElement(new GrowthEquipmentParameters()) },
        SupportsNewSeason: true)
    {
        Calendar = [new()],
    };

    public JsonElement ConfigureParameters(JsonElement? submitted)
    {
        if (submitted is null) return JsonSerializer.SerializeToElement(new GrowthEquipmentParameters());
        if (submitted is not { ValueKind: JsonValueKind.Object } value
            || value.EnumerateObject().ToArray() is not [{ Name: "pointsPerClear", Value: var points }]
            || points.ValueKind != JsonValueKind.Number || !points.TryGetInt32(out var gain) || gain is < 1 or > 200)
            throw new ArgumentException("每次通关点数须为 1 到 200 之间的整数。");
        return JsonSerializer.SerializeToElement(new GrowthEquipmentParameters(gain));
    }

    public JsonElement? DescribeParameters(EventConfiguration configuration) => configuration.Parameters;

    public async ValueTask<ManagedEventAvailability> CheckAvailabilityAsync(EventConfiguration configuration,
        bool prepareState, CancellationToken ct)
    {
        if (configuration.EndsAt?.ToUnixTimeSeconds() > int.MaxValue)
            return new("活动结束时间超出装备期限字段范围。");
        try
        {
            if (await rules.RewardsAsync(ct).ConfigureAwait(false) is null)
                return new("请检查灵跃礼盒与两张兑换券的配对。强化券须列出全部永久武器，且这些武器须允许强化。");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new($"无法读取灵跃武器活动素材。{error.Message}");
        }
        return new(null);
    }

    public async ValueTask ValidatePeriodChangeAsync(EventConfiguration current, DateTimeOffset startsAt,
        DateTimeOffset endsAt, CancellationToken ct)
    {
        if ((current.StartsAt != startsAt || current.EndsAt != endsAt)
            && await progress.HasProgressAsync(current.SeasonId, ct).ConfigureAwait(false))
            throw new ArgumentException("已有装备采用本期截止时间，改期请新建期次。");
    }
}

internal sealed record GrowthEquipmentParameters([property: JsonPropertyName("pointsPerClear")] int PointsPerClear = 1);

internal sealed record GrowthEquipmentRedemption(int CouponItemId, GrowthEquipmentProgress Progress);

internal sealed record GrowthEquipmentRewards(int WeaponBox, GrowthEquipmentCoupons Coupons,
    IReadOnlyDictionary<int, int> WeaponPairs, IReadOnlySet<int> PermanentWeapons)
{
    internal bool IsRegistered(ItemSnapshot item, ItemIdentity? uid, DateTimeOffset now) =>
        uid is not null && item.ItemUid == uid && !item.IsMirror && (item.Lifetime.IsPermanent
            ? PermanentWeapons.Contains(item.ItemId)
            : WeaponPairs.ContainsKey(item.ItemId) && !item.Lifetime.IsExpired(now));
}

public sealed class GrowthEquipmentRuleService(IItemPlacementRuleService items, IDungeonDefinitionSource dungeons,
    IPackageOpeningDefinitionSource packages, IEquipmentReinforcementDefinitionSource reinforcement,
    IStackableActionDefinitionSource stackables, IGrowthEquipmentDefinitionSource definitions,
    IEquipmentDefinitionSource equipment, IItemUseRuleService itemUse)
{
    private const int DailyLimit = 5;
    private const int PointLimit = 200;
    private const int ReinforcementCost = 5;
    private const byte ReinforcementLevel = 11;
    private volatile GrowthEquipmentRewards? verified;

    // Reserve declared roles before validation so a broken event cannot use the ordinary opening/ticket paths.
    internal int? WeaponBox => definitions.Read()?.WeaponBox;
    internal bool HandlesBox(int itemId) => definitions.Read()?.ReservedBoxes.Contains(itemId) == true;
    internal bool HandlesCoupon(int itemId) => definitions.Read()?.ReservedCoupons.Contains(itemId) == true;
    internal bool IsReinforcementCoupon(int itemId) => definitions.Read()?.Coupons?.Reinforcement == itemId;
    internal bool IsPermanentCoupon(int itemId) => definitions.Read()?.Coupons?.Permanent == itemId;

    internal static int ClearsOnDay(GrowthEquipmentProgress progress, int day) =>
        progress.Day == day ? progress.DailyClears : 0;

    internal GrowthEquipmentRedemption? FindRedemption(GrowthEquipmentAction action, GrowthEquipmentProgress progress,
        GrowthEquipmentRewards rewards) =>
        action switch
        {
            GrowthEquipmentAction.Reinforce when !progress.Reinforced && progress.Points >= ReinforcementCost =>
                new(rewards.Coupons.Reinforcement, progress with { Points = progress.Points - ReinforcementCost, Reinforced = true }),
            GrowthEquipmentAction.MakePermanent when !progress.Permanent && progress.Points >= PointLimit =>
                new(rewards.Coupons.Permanent, progress with { Points = progress.Points - PointLimit, Permanent = true }),
            _ => null,
        };

    internal GrowthEquipmentProgress? AfterDungeonClear(EventConfiguration configuration, GrowthEquipmentProgress progress, int day)
    {
        var clears = ClearsOnDay(progress, day);
        if (clears >= DailyLimit || progress.Points >= PointLimit) return null;
        var parameters = configuration.Parameters?.Deserialize<GrowthEquipmentParameters>() ?? new();
        return progress with { Points = CappedPoints(progress, parameters.PointsPerClear), Day = day, DailyClears = clears + 1 };
    }

    internal GrowthEquipmentProgress? AfterLogin(GrowthEquipmentProgress progress) => AddPoints(progress, 1);

    internal GrowthEquipmentProgress? AfterLevelGain(GrowthEquipmentProgress progress, int levels) =>
        AddPoints(progress, levels * 10L);

    private static GrowthEquipmentProgress? AddPoints(GrowthEquipmentProgress progress, long increase)
    {
        var points = CappedPoints(progress, increase);
        return points == progress.Points ? null : progress with { Points = points };
    }

    private static int CappedPoints(GrowthEquipmentProgress progress, long increase) =>
        (int)Math.Min(PointLimit, progress.Points + increase);

    internal async ValueTask<GrowthEquipmentRewards?> RewardsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (verified is { } ready) return ready;
        if (definitions.Read() is not { WeaponBox: { } boxId, Coupons: { } coupons }
            || !await ActivityWeaponBoxUse.CanOpenAsync(itemUse, boxId, ct).ConfigureAwait(false)
            || await items.PlacementForAsync(boxId, ct).ConfigureAwait(false) is not { WorldClass: ItemWorldClass.Interchangeable }
            || await items.PlacementForAsync(coupons.Reinforcement, ct).ConfigureAwait(false) is not { WorldClass: ItemWorldClass.Interchangeable }
            || await items.PlacementForAsync(coupons.Permanent, ct).ConfigureAwait(false) is not { WorldClass: ItemWorldClass.Interchangeable }
            || await reinforcement.GetTicketAsync(coupons.Reinforcement, ct).ConfigureAwait(false) is not
            {
                Kind: EquipmentUpgradeKind.Reinforcement, TargetLevel: ReinforcementLevel, SuccessRatePercent: 100,
                ApplyMode: "fixed", ApplyValue: -1, AllowedTargetItemIds: { Count: > 0 } targets,
            }
            || await stackables.GetAsync(coupons.Permanent, ct).ConfigureAwait(false) is not
                { Action: "[change growth equipment]", IsReadable: true, ActionPairs: { Count: > 0 } pairs })
            return null;

        // A choice may occur in more than one job category. Every distinct choice needs exactly one
        // permanent twin, and the reinforcement ticket must name exactly those twins.
        if (await packages.GetAsync(boxId, ct).ConfigureAwait(false) is not
            {
                Kind: OpeningPackageKind.Selection, RequiredActivity: OpeningPackageActivity.GrowthEquipment,
                Diagnostics.IsEmpty: true, SelectionCount: 1, SourceCount: 1, PurchaseSelectionGroups: 0,
                MaterialCount: 0, GoldCost: 0, FixedRewards.IsEmpty: true, Pools.IsEmpty: true,
            } box || pairs.Count != targets.Count)
            return null;
        var weapons = new Dictionary<int, int>();
        foreach (var (from, to) in pairs)
            if (from <= 0 || to <= 0 || targets.Contains(from) || !weapons.TryAdd(from, to)) return null;
        var choices = box.Categories.SelectMany(category => category.Rewards).ToArray();
        if (choices.Any(reward => reward.Count != 1) || !targets.SetEquals(weapons.Values)
            || !weapons.Keys.ToHashSet().SetEquals(choices.Select(reward => reward.ItemId)))
            return null;
        foreach (var (from, to) in weapons)
            if (!await HasWeaponPairAsync(from, to, ct).ConfigureAwait(false)) return null;
        return verified = new(boxId, coupons, weapons.ToFrozenDictionary(), weapons.Values.ToFrozenSet());
    }

    private async ValueTask<bool> HasWeaponPairAsync(int temporaryWeapon, int permanentWeapon, CancellationToken ct) =>
        await items.PlacementForAsync(temporaryWeapon, ct).ConfigureAwait(false) is { WorldClass: ItemWorldClass.Equipment } starter
        && await items.PlacementForAsync(permanentWeapon, ct).ConfigureAwait(false) is
            { WorldClass: ItemWorldClass.Equipment, Lifetime.IsLimited: false } permanent
        && !starter.Lifetime.IsLimited && starter.ItemKind == permanent.ItemKind && starter.Traits == permanent.Traits
        && await items.WornSlotForAsync(temporaryWeapon, ct).ConfigureAwait(false) == EquipmentGrowthDomainService.WeaponSlot
        && await items.WornSlotForAsync(permanentWeapon, ct).ConfigureAwait(false) == EquipmentGrowthDomainService.WeaponSlot
        && await equipment.GetForModificationAsync(permanentWeapon, ct).ConfigureAwait(false) is { } target
        && !target.ImpossibleContents.Contains("upgrade");

    /// <summary>
    /// Other duration tickets use their own pair list. No alias may bypass the event's UID and season checks.
    /// </summary>
    internal async ValueTask<int?> PairTicketTargetAsync(int ticketId, int weaponId, CancellationToken ct)
    {
        if (HandlesCoupon(ticketId)
            || await stackables.GetAsync(ticketId, ct).ConfigureAwait(false) is not
                { Action: "[change growth equipment]", IsReadable: true, ActionPairs: { Count: > 0 } pairs })
            return null;
        foreach (var (from, to) in pairs)
        {
            if (from != weaponId || from == to) continue;
            if (await IsEventWeaponAsync(weaponId, ct).ConfigureAwait(false)) return null;
            return await items.PlacementForAsync(from, ct).ConfigureAwait(false) is { WorldClass: ItemWorldClass.Equipment } starter
                && await items.PlacementForAsync(to, ct).ConfigureAwait(false) is
                    { WorldClass: ItemWorldClass.Equipment, Lifetime.IsLimited: false } permanent
                && starter.ItemKind == permanent.ItemKind
                && await items.WornSlotForAsync(from, ct).ConfigureAwait(false) is { } slot
                && await items.WornSlotForAsync(to, ct).ConfigureAwait(false) == slot
                ? to : null;
        }
        return null;
    }

    private async ValueTask<bool> IsEventWeaponAsync(int itemId, CancellationToken ct)
    {
        if (definitions.Read() is not { } declaration) return false;
        foreach (var boxId in declaration.ReservedBoxes)
        {
            if (verified is { } ready && ready.WeaponBox == boxId)
            {
                if (ready.WeaponPairs.ContainsKey(itemId)) return true;
                continue;
            }
            // A broken declaration prevents opening but still identifies the affected weapons.
            // Opening diagnostics must not reject an unrelated ticket and weapon pair.
            if (await packages.GetAsync(boxId, ct).ConfigureAwait(false) is { } box
                && box.Categories.Any(category => category.Rewards.Any(reward => reward.ItemId == itemId))) return true;
        }
        return false;
    }

    internal async ValueTask<bool> RecommendedAsync(int dungeonId, int level, CancellationToken ct) =>
        await dungeons.GetAsync(dungeonId, ct).ConfigureAwait(false) is { } dungeon
        && DungeonRecommendation.IsRecommended(dungeon, level);
}

internal static class ActivityWeaponBoxUse
{
    // Activation has no selected character. Check whether any reachable character and place can
    // pass the real opening judgement. The actual opener's level, job and cooldown are checked again.
    internal static async ValueTask<bool> CanOpenAsync(IItemUseRuleService use, int itemId, CancellationToken ct,
        (byte Job, byte Level)? recipient = null)
    {
        if (await use.RuleForAsync(itemId, ct).ConfigureAwait(false) is not
            {
                IsReadable: true, IsConsumedOnUse: true, StackableType: "[booster selection]",
                MinimumLevel: <= byte.MaxValue, Action: null, ConsumeItems.Count: 0, ExpBonusRate: 0,
            } rule || rule.RootTags.Any(ItemUseRule.IsClientPotionEffectTag)) return false;
        var family = recipient is { } owner ? CharacterJobFamilies.Resolve(owner.Job)
            : Enumerable.Range(0, byte.MaxValue + 1).Select(id => CharacterJobFamilies.Resolve((byte)id))
                .FirstOrDefault(rule.Jobs.Allows);
        var level = recipient?.Level ?? (byte)Math.Max(1, rule.MinimumLevel);
        var place = new[] { ItemUsePlace.Village, ItemUsePlace.SeriaRoom, ItemUsePlace.Dungeon }
            .FirstOrDefault(rule.Places.Allows);
        return family != QuestJobRequirement.Unrecognized && place != ItemUsePlace.Unrecognized
            && use.Judge(rule, new(level, family, place, false)) == ItemUsability.Allowed;
    }
}
