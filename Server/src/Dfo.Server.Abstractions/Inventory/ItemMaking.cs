using System.Collections.Immutable;

namespace Dfo.Server.Abstractions.Inventory;

public sealed record ItemMakingThreshold(int Points, int CharacterLevel);
public readonly record struct ItemMakingBand(byte Minimum, byte Maximum, int Weight);
public sealed record ItemMakingUpgrade(ItemMakingBand Common, ItemMakingBand Rare);
public sealed record ItemMakingTable(
    ImmutableArray<ItemMakingThreshold> Levels,
    int GainBase, int GainRange, int LevelDifferenceLimit,
    ImmutableDictionary<int, ItemMakingUpgrade> Upgrades);

public interface IItemMakingDefinitionSource
{
    ItemMakingTable Load();
}

public sealed record ItemMakingChange(byte Category, ushort Gain, ItemMakingStatus Status);
public enum ItemMakingStatus : byte
{
    Gained = 0,
    DrawingTooLow = 0x0D,
    CharacterLevelLimit = 0x16,
}
