using System.Collections.Frozen;

namespace Dfo.Server.Abstractions.Content;

/// <summary>
/// A21 compares the catalog item template (+0x14), independently of the product number.
/// See knowledge/domains/shop/README.md for the client branches and coverage.
/// </summary>
public static class A21CeraShopServices
{
    public const int CharacterRenameCard = 2682290;
    public const int CharacterSlotKit = 2660239;
    public const int SkillBuildTicket = 821;

    private static readonly FrozenDictionary<int, InventoryExpansionGrant> Expansions = CreateExpansions();

    public static bool IsPremium(int itemId) => itemId is CharacterRenameCard or CharacterSlotKit or SkillBuildTicket;
    public static bool IsBound(int itemId) => IsPremium(itemId) || Expansions.ContainsKey(itemId);
    public static InventoryExpansionGrant? FixedExpansion(int itemId) => Expansions.GetValueOrDefault(itemId);

    private static FrozenDictionary<int, InventoryExpansionGrant> CreateExpansions()
    {
        var grants = new Dictionary<int, InventoryExpansionGrant>();
        // ClientStatic, VA 00B1BA20, 00B1BC80 and 00B1C590. Order is by current stage.
        int[] cargo = [50, 57, 58, 59, 60, 61, 62, 2660235, 2660236, 10098631, 10098632, 10098633];
        for (var stage = 0; stage < cargo.Length; stage++)
            grants.Add(cargo[stage], new(InventoryExpansionKind.PersonalCargo, 24 + stage * 16));
        int[] main = [2660296, 2660297, 2683675];
        for (var stage = 0; stage < main.Length; stage++)
            grants.Add(main[stage], new(InventoryExpansionKind.Main, (stage + 1) * 8));
        for (var stage = 0; stage < 15; stage++)
            grants.Add(2683901 + stage, new(InventoryExpansionKind.Avatar, (stage + 1) * 7));
        return grants.ToFrozenDictionary();
    }
}
