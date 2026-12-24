using Dfo.Server.Data.World;

namespace Dfo.Server.Data.Inventory;

public enum EquipmentEffectRuneRejection
{
    None,
    NoSession,
    InvalidRequest,
    NotInTown,
    RuneUnavailable,
    TargetUnavailable,
    NotEquipment,
    InvalidTarget,
    SealedTarget,
    Locked,
    SameEffect,
    NoEffectToRemove,
}

/// <summary>Values staged within the command transaction; publish only after commit.</summary>
public sealed record EquipmentEffectRuneReceipt(
    SelectedSessionIdentity Session,
    BusinessSlot RuneSlot,
    int RuneItemId,
    BusinessSlot TargetSlot,
    ItemSnapshot Target,
    ushort AppliedEffectId,
    DateTimeOffset PreparedAt);

public sealed record EquipmentEffectRuneResult(
    EquipmentEffectRuneRejection Rejection,
    EquipmentEffectRuneReceipt? Receipt = null)
{
    public bool Succeeded => Rejection == EquipmentEffectRuneRejection.None && Receipt is not null;
}
