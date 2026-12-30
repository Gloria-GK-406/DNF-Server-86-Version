using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Protocol.Game.QuestClearCoupon;

namespace Dfo.Server.Protocol.Tests.Game.QuestClearCoupon;

public sealed class QuestClearCouponActionsTests
{
    [Fact]
    public void A_code_owned_twice_fails_when_the_table_is_built()
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
            new QuestClearCouponActions([new FakeAction("A", [5]), new FakeAction("B", [6, 5])]));

        Assert.Contains("action 5", failure.Message);
    }

    [Fact]
    public void Each_action_has_one_owner_before_the_source_is_read()
    {
        var owner = new FakeAction("Owner", [5, 7]);
        var table = new QuestClearCouponActions([owner]);

        Assert.Same(owner, table.OwnerOf(5));
        Assert.Same(owner, table.OwnerOf(7));
        Assert.Null(table.OwnerOf(6));
        Assert.Equal([5u, 7u], table.RegisteredActions.Order());
    }

    private sealed class FakeAction(string name, uint[] actions) : IQuestClearCouponAction
    {
        public string Name => name;
        public IReadOnlyCollection<uint> Actions => actions;

        public ValueTask<QuestClearCouponSettlement> UseAsync(QuestClearCouponLine line, IEffectFootprintRecorder footprint,
            CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<bool> ProjectAsync(QuestClearCouponLine line, QuestClearCouponSettlement settled, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
