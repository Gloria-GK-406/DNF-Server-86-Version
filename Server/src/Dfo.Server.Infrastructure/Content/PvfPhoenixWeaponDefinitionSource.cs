using System.Collections.Frozen;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Events;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfPhoenixWeaponDefinitionSource(PvfArchiveProvider provider, PvfActivityStackableIndex stackables)
    : IPhoenixWeaponDefinitionSource
{
    private const string Path = "event/chn_event/chn_growsupport.evt";
    internal const string WeaponPath = "event/chn_event/chn_phoenixweapon.evt";
    private const string LevelReward = "[levelup reward]";
    private const string Starter = "[server phoenix starter box]";
    private static readonly PvfField<IReadOnlyList<PvfToken>> Exchange = PvfField.Tokens("[change weapon item index]");
    private static readonly PvfField<IReadOnlyList<PvfToken>> ExchangeLevel = PvfField.Tokens("[change phoenix weapon by upgrade value]");
    private static readonly PvfField<IReadOnlyList<PvfToken>> Weapons = PvfField.Tokens("[phoenix weapon list]");
    private static readonly PvfField<IReadOnlyList<PvfToken>> Voucher = PvfField.Tokens("[change period item index]");
    private readonly Lazy<PhoenixWeaponEquipment?> equipment = new(() => ReadEquipment(provider, stackables));

    public IReadOnlyList<PhoenixLevelReward> ReadLevels()
    {
        if (!provider.IsConfigured) return [];
        var archive = provider.Archive;
        var definition = PvfDocument.TryOpen(archive, Path);
        var section = definition?.Sections.SingleOrDefault(section => section.Name == LevelReward);
        if (section is null) return [];
        var values = PvfField.Int32List(LevelReward).Decode(archive, section.Values, Path);
        if (values.Count != IPhoenixWeaponDefinitionSource.TierCount * 2)
            throw new InvalidDataException($"{Path}: expected seven level and item pairs.");

        var rewards = values.Chunk(2).Select(pair => new PhoenixLevelReward(pair[0], pair[1])).ToArray();
        var previous = 0;
        foreach (var reward in rewards)
        {
            if (reward.RequiredLevel <= previous || reward.RequiredLevel > byte.MaxValue || reward.ItemId <= 0)
                throw new InvalidDataException($"{Path}: invalid level reward ordering or item.");
            previous = reward.RequiredLevel;
        }
        return rewards;
    }

    public PhoenixWeaponEquipment? ReadEquipment() => equipment.Value;

    private static PhoenixWeaponEquipment? ReadEquipment(PvfArchiveProvider provider, PvfActivityStackableIndex stackables)
    {
        var boxes = stackables.FindByExtension(Starter, "[booster selection]")
            .Where(item => PvfStackableExtensions.Enabled(item.Extension, Starter))
            .Select(item => item.ItemId).ToArray();
        if (boxes.Length == 0) return null;
        try
        {
            if (boxes.Length == 1 && PvfDocument.TryOpen(provider.Archive, WeaponPath)?.AtRoot() is { } activity
                && activity.TryRead(Exchange, PvfRepeats.AsUndeclared, out var values)
                && values is [{ Kind: PvfTokenKind.Int32, Value: > 0 } exchange] && exchange.Value != boxes[0]
                && activity.TryRead(ExchangeLevel, PvfRepeats.AsUndeclared, out var levels)
                && levels is [{ Kind: PvfTokenKind.Int32, Value: >= 1 and <= 31 } level])
                return new(Array.AsReadOnly(boxes), new(exchange.Value, (byte)level.Value), ReadWeaponPairs(activity));
        }
        catch (Exception error) when (PvfActivityStackableIndex.Unavailable(error)) { }
        // Even a broken event owns its marked boxes. Never fall through to an ordinary permanent grant.
        return new(Array.AsReadOnly(boxes), null, FrozenDictionary<int, int>.Empty);
    }

    public IReadOnlyList<PhoenixClearReward> ReadClearRewards()
    {
        if (!provider.IsConfigured || PvfDocument.TryOpen(provider.Archive, Path)?.AtRoot() is not { } document)
            return [];
        var values = document.Read(PvfField.Int32List("[proper dungeon clear reward]", optional: true));
        if (values is null) return [];
        if (values.Count != IPhoenixWeaponDefinitionSource.ClearTierCount * 2)
            throw new InvalidDataException($"{Path}: expected six clear count and item pairs.");
        var rewards = values.Chunk(2).Select(pair => new PhoenixClearReward(pair[0], pair[1])).ToArray();
        var previous = 0;
        foreach (var reward in rewards)
        {
            if (reward.RequiredClears <= previous || reward.ItemId <= 0)
                throw new InvalidDataException($"{Path}: invalid clear reward ordering or item.");
            previous = reward.RequiredClears;
        }
        return rewards;
    }

    public PhoenixLevelReward? ReadUpgradeReward()
    {
        if (!provider.IsConfigured || PvfDocument.TryOpen(provider.Archive, WeaponPath)?.AtRoot() is not { } document)
            return null;
        var level = document.Read(PvfField.Int32("[upgrade item reward value]", optional: true, minimum: 1, maximum: 31));
        var item = document.Read(PvfField.Int32("[phoenix aura item index]", optional: true, minimum: 1));
        return level > 0 && item > 0 ? new(level, item) : null;
    }

    public int? ReadPermanentVoucher() => provider.IsConfigured
        && PvfDocument.TryOpen(provider.Archive, WeaponPath)?.AtRoot() is { } document
        && VoucherId(document) is { } voucher
        && stackables.Find("[change phoenix period]", "[etc]").Any(item => item.ItemId == voucher
            && item.Extension is null
            && item.Action is [_, { Kind: PvfTokenKind.Int32, Value: 0 }, { Kind: PvfTokenKind.Int32, Value: 0 }])
            ? voucher : null;

    internal static int? VoucherId(PvfDocument activity) =>
        activity.TryRead(Voucher, PvfRepeats.AsUndeclared, out var change)
        && change is [{ Kind: PvfTokenKind.Int32, Value: > 0 } voucher] ? voucher.Value : null;

    internal static IReadOnlyDictionary<int, int> ReadWeaponPairs(PvfDocument activity)
    {
        if (!activity.TryRead(Weapons, PvfRepeats.AsUndeclared, out var values)
            || values.Count == 0 || values.Count % 2 != 0
            || values.Any(value => value is not { Kind: PvfTokenKind.Int32, Value: > 0 })
            || values.Select(value => value.Value).Distinct().Count() != values.Count)
            return FrozenDictionary<int, int>.Empty;
        return values.Chunk(2).ToFrozenDictionary(pair => pair[0].Value, pair => pair[1].Value);
    }
}
