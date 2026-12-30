using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Application.Marriage;

internal sealed class MarriageHousingRuleService(IMarriageHousingContentSource content, INpcShopDefinitionSource shops)
    : IMarriageHousingRuleService
{
    public MarriageHousingContent Content() => content.Load();

    public bool SoldAt(int itemId, int shopId)
    {
        var rules = content.Load();
        var furniture = rules.Furniture.ContainsKey(itemId);
        return furniture ? shopId == 1206 : shopId == 1207 && rules.Supplies.Contains(itemId);
    }

    public int? RingTicket(int targetLevel) =>
        content.Load().RingTicketsByLevel.TryGetValue(targetLevel, out var ticket) && ticket > 0 ? ticket : null;

    public ValueTask<NpcShopItemDefinition?> ShopItemAsync(int itemId, CancellationToken ct) => shops.GetItemAsync(itemId, ct);

    public int TreeRewardWeight() => content.Load().Rewards.Sum(x => x.Weight);

    public HousingTreeReward TreeRewardAt(int ticket)
    {
        foreach (var reward in content.Load().Rewards) { if (ticket < reward.Weight) return reward; ticket -= reward.Weight; }
        throw new InvalidOperationException("Invalid tree reward weights.");
    }
}
