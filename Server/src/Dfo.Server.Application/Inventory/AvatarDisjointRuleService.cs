using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed class AvatarDisjointRuleService(IAvatarDisjointDefinitionSource definitions)
{
    public async ValueTask<IReadOnlyList<ItemDeliveryGrant>> RollAsync(int itemId, int seed, CancellationToken ct)
    {
        if (await definitions.GetAvatarAsync(itemId, ct).ConfigureAwait(false) is not
            { Timed: false, ProhibitsDisjoint: false, Grade: >= 1 and <= 3 } template)
            return [];
        var random = new Random(seed);
        var counts = new Dictionary<int, int>();
        foreach (var pool in definitions.RewardPools(template.Grade))
        {
            for (var i = 0; i < pool.PickCount; i++)
            {
                var roll = random.NextInt64(pool.TotalWeight);
                foreach (var entry in pool.Entries)
                {
                    roll -= entry.Weight;
                    if (roll >= 0) continue;
                    counts[entry.ItemId] = checked(counts.GetValueOrDefault(entry.ItemId) + entry.Count);
                    break;
                }
            }
        }
        return counts.Select(pair => new ItemDeliveryGrant(pair.Key, pair.Value)).ToArray();
    }
}
