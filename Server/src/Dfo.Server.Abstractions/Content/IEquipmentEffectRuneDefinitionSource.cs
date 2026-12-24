namespace Dfo.Server.Abstractions.Content;

/// <summary>An <c>[equipment effect]</c> rune template and the effect id its <c>[int data]</c> applies (0 removes).</summary>
public sealed record EquipmentEffectRuneDefinition(int RuneItemId, ushort EffectId)
{
    public bool IsRemoval => EffectId == 0;
}

public interface IEquipmentEffectRuneDefinitionSource
{
    ValueTask<EquipmentEffectRuneDefinition?> FindAsync(int runeItemId, CancellationToken cancellationToken);
}
