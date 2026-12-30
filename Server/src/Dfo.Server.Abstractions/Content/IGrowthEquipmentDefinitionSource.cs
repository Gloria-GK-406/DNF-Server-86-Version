namespace Dfo.Server.Abstractions.Content;

/// <summary>Marked boxes and their declared coupons stay reserved even when they are outside the active event.</summary>
public sealed record GrowthEquipmentDefinition(int? WeaponBox, GrowthEquipmentCoupons? Coupons,
    IReadOnlySet<int> ReservedBoxes, IReadOnlySet<int> ReservedCoupons);

public sealed record GrowthEquipmentCoupons(int Reinforcement, int Permanent);

public interface IGrowthEquipmentDefinitionSource
{
    GrowthEquipmentDefinition? Read();
}
