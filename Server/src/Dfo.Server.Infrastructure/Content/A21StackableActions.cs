namespace Dfo.Server.Infrastructure.Content;

/// <summary>
/// A21 client dispatch, not a list of server rewards. See the ClientStatic notes on CMD
/// 0051, 037A, 03DC, 019E and 0450. A declared native action takes precedence over the
/// built-in fallback at 01607A11. The caller must check the script shape independently.
/// </summary>
internal static class A21StackableActions
{
    // 015FEB70, keyed by template when the definition has no action.
    internal const int ResealWax = 14; // 07
    internal const int PetRename = 25; // 12
    internal static bool IsQualityBox(int id) => id is 15 or 897; // 09
    internal static bool IsEquipmentDrill(int id) => id is 2749124 or 10005065 or 490002488 or 490003035; // 22
    internal static bool IsBlessedBox(int id) => id is 2682272 or 2683808; // 34
    internal const int SacredCapsule = 2683804;
    internal static bool IsCapsuleTool(int id) => id is 2683240 or 2683241 or SacredCapsule; // 57

    // 015F8418 -> 02397620, window F7. The server still needs the settlement policy.
    internal static bool HasCardBinderWindow(int id) =>
        id is 2600479 or 2600480 or 2600481 or 2682573 or 2682574 or 2682575 or 10006169 or 10099009;

    // 015F6570 instantiates the local recovery, coin and protection handlers.
    internal static bool IsRecovery(int id) => id is 8 or 1085;
    internal const int RoyalProtection = 10002835;
    internal static bool IsFateCoin(int id) => id is 1238 or 2600011;

    // 016DC690 checks this group and then the dynamic stamina list. The unlimited form belongs
    // to the group too, but is never settled as a single-use potion.
    internal static bool IsStaminaPotion(int id) => id is
        10005376 or 10005909 or 10006075 or 10006487 or 10087825 or 10099007 or 490000028 or 490000113
        or 490000702 or 490001415 or 490002087 or 490002492 or 490003164 or 490003223 or 490700369;

    // 02B66D02 and 02B66D61 select just two entries from the alchemist's shared table.
    internal const int ReinforcementCrystal = 10007343;
    internal static bool IsReinforcementPotion(int id) => id is 2600025 or ReinforcementCrystal;

    // 014B2972 selects this pair for list 0. Other lists also have generic senders.
    internal const int AmazingBox = 10007368;
    internal const int LuckyHammer = 10007367;
}
