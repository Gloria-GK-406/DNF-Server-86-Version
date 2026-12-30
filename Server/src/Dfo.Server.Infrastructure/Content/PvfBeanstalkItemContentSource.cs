using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Events;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfBeanstalkItemContentSource(PvfActivityStackableIndex index) : IBeanstalkItemContentSource
{
    private readonly Lazy<BeanstalkItems?> items = new(() => Read(index));

    public BeanstalkItems? Load() => items.Value;

    private static BeanstalkItems? Read(PvfActivityStackableIndex index)
    {
        var current = index.Find("[compound item]")
            .Where(row => PvfStackableExtensions.Enabled(row.Extension, "[server beanstalk potion]"))
            .Select(row => (Potion: row, Expected: row.ItemId));
        // The original potion predates the self-target action. An explicit tag on another
        // red envelope must never turn that envelope into a cultivation item.
        var historical = index.Find("[Red envelope item]")
            .Where(row => PvfStackableExtensions.LegacyBeanstalk(row.Extension))
            .Select(row => (Potion: row, Expected: 0));
        if (current.Concat(historical).Take(2).ToArray() is not [{ Potion: var potion, Expected: var expected }]
            || potion.Action is not [_, { Kind: PvfTokenKind.Int32 } target]
            || target.Value != expected || index.SingleMaterial(potion.ItemId) is not { } leaf) return null;
        return new(potion.ItemId, leaf);
    }
}
