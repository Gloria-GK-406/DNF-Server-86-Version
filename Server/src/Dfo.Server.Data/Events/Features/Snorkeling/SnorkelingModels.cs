namespace Dfo.Server.Data.Events;

public static class SnorkelingContent
{
    public const int EventId = 2361;
    public const int NpcId = 20184;
    public const int ShopId = 1293;
    public const string SharkRegularMapPath = "Common/(R)Gate_Seria.map";
    public const string SharkAlternateMapPath = "Common/(F)Gate_Seria.map";
    public const int SharkX = 205;
    public const int SharkY = 339;
    public const int MilestoneItem = 490002424;
    public const int Milestone = 10;
    public const int MaxDives = 6;
    public const int MaxEquipmentLevel = 4;
    public const int DrawRange = 1000;
}

public sealed record SnorkelingProgress(long GameDay, int DivesToday, int RecommendedClears,
    bool TicketUsed, int TotalDives, int EquipmentLevel);

public sealed record SnorkelingState(int TotalDives, int Remaining, int RecommendedClears, int DivesToday, int EquipmentLevel);

public enum SnorkelingCatch { Coral, FirstFish, SecondFish, ThirdFish, FourthFish }

public sealed record SnorkelingResult(SnorkelingState State, SnorkelingCatch Catch);
