namespace Dfo.Server.Abstractions.Events;

public sealed record JewelryBattleContent(int TicketId, int TicketCount, int DailyLimit, int? FragmentId,
    int CoinId, IReadOnlyDictionary<int, int> CoinsByScore, IReadOnlyDictionary<int, int> Milestones);

public interface IJewelryBattleContentSource
{
    JewelryBattleContent? Load();
}
