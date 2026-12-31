namespace Dfo.Server.Data.Inventory;

/// <summary>Only explicit reward IDs carry these meanings. Zero is also an empty slot in other contexts.</summary>
public static class SpecialItemIds
{
    public const int Gold = 0;
    public const int TokenCera = 2681762;
    public const int HappyTokenCera = 2681917;

    public static bool IsVoucher(int itemId) => itemId is TokenCera or HappyTokenCera;
    public static bool IsBalance(int itemId) => itemId == Gold || IsVoucher(itemId);
}
