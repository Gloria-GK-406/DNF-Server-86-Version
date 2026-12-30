namespace Dfo.Server.Data.Events;

public sealed record BingoNativeReward(int ItemId, int Count);

public sealed record BingoNativeContent(IReadOnlyDictionary<byte, byte[]> Boards, IReadOnlyDictionary<byte, byte> Answers,
    IReadOnlyList<BingoNativeReward> Rewards)
{
    public const int Width = 9;
    public const int CellCount = Width * Width;
    public const int Center = CellCount / 2;
    public const int NumberBandWidth = 10;
    public const int BoxBands = 5;
    public const int RewardStages = 8;
}

public sealed record BingoNativeProgress(byte BoardKey, byte[] Marks, int Day, int Awarded, int Clears, bool ResetUsed,
    int ClaimedThrough);

public sealed record BingoNativeView(BingoNativeProgress Progress, ushort[] BoxCounts, int Lines, ushort ResetClearRequirement,
    byte AvailableResets)
{
    public bool RewardPending => Lines >= BingoNativeContent.RewardStages
        && Progress.ClaimedThrough < BingoNativeContent.RewardStages;
}

public enum BingoNativeAction { Open, Quiz, Claim, Reset }
public enum BingoNativeStatus { Ok, Unavailable, NoBox, WrongAnswer, NotEarned, AlreadyDone, ResetUnavailable }
