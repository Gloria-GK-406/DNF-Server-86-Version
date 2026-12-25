using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Application.Tests.Inventory;

[Trait("Category", "Unit")]
public sealed class AvatarDisjointRuleTests
{
    [Theory]
    [InlineData(1, 1, 9)]
    [InlineData(2, 5, 3)]
    [InlineData(3, 7, 1)]
    public async Task Seeded_draws_follow_each_pool_and_merge_quantities(int grade, int picks, int weight)
    {
        var pool = PvfAvatarDisjointDefinitionSource.ParsePool([picks, 11, weight, 2, 1, 12, 3, 1, 0], "fixture");
        Assert.True(pool.Entries[0].Special);
        var rules = new AvatarDisjointRuleService(new Source(grade, [pool, new(2, [new(13, 1, 3, false)])]));
        var seeds = new Random(176);
        var hits = 0;
        const int trials = 5000;
        for (var i = 0; i < trials; i++)
        {
            var grants = (await rules.RollAsync(100, seeds.Next(), default)).ToDictionary(g => g.ItemId, g => g.Count);
            Assert.Equal(6, grants[13]);
            var first = grants.GetValueOrDefault(11);
            Assert.Equal(0, first % 2);
            Assert.Equal(picks, first / 2 + grants.GetValueOrDefault(12));
            hits += first / 2;
        }
        var expected = (double)weight / (weight + 3);
        Assert.InRange((double)hits / (trials * picks), expected - 0.02, expected + 0.02);
    }

    [Fact]
    public void Invalid_pool_is_rejected_as_a_whole()
    {
        int[][] invalid = [[], [1], [2, 1, 1, 1], [0, 1, 1, 1, 1], [1, 1, 1, 1, 0, 2, -1, 1, 0],
            [1, 0, 1, 1, 0], [1, 1, 1, 0, 0], [1, 1, 1, 1, 2]];
        foreach (var values in invalid)
            Assert.Throws<InvalidDataException>(() => PvfAvatarDisjointDefinitionSource.ParsePool(values, "fixture"));
    }

    private sealed class Source(int grade, IReadOnlyList<AvatarDisjointPool> pools) : IAvatarDisjointDefinitionSource
    {
        public ValueTask<AvatarDisjointTemplate?> GetAvatarAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult<AvatarDisjointTemplate?>(new(grade, false, false));

        public IReadOnlyList<AvatarDisjointPool> RewardPools(int requestedGrade) => requestedGrade == grade ? pools : [];
    }
}
