using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Abstractions.Inventory;

public sealed record EquipmentEffectRuneDecision(
    EquipmentEffectRuneRejection Rejection,
    ushort? NextEffectId = null)
{
    public bool Allowed => Rejection == EquipmentEffectRuneRejection.None && NextEffectId is not null;
}

public interface IEquipmentEffectRuneRuleService
{
    ValueTask<EquipmentEffectRuneDecision> EvaluateAsync(
        ItemSnapshot rune,
        ItemSnapshot target,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}
