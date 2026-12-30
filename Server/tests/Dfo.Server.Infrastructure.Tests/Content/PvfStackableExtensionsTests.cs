using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

[Trait("Category", "Unit")]
public sealed class PvfStackableExtensionsTests
{
    private static readonly ItemUseRule Potion = new(true, 0, 99, 1, ItemJobRestriction.Any,
        ItemPlaceRestriction.Anywhere, EffectDurationMilliseconds: 60000) { StackableType = "[waste]" };

    private static PvfSection Flag(string tag, params int[] args) =>
        new(tag, args.Select(value => new PvfToken(PvfTokenKind.Int32, value)).ToArray());

    private static ItemUseRule Apply(string path, ItemUseRule rule, params PvfSection[] flags) =>
        PvfStackableExtensions.Apply(rule, PvfStackableExtensions.Resolve(flags, path == "stackable/book_skill1.stk" ? Flag("[server skill points]", 5, 0) : null));

    [Fact]
    public void Explicit_values_replace_stock_and_new_scripts_do_not_inherit_unrelated_grants()
    {
        var book = Potion with { StackableType = "[etc]" };
        const string stock = "stackable/book_skill1.stk";
        Assert.Equal(5, Apply(stock, book).SkillPoints?.Sp);
        Assert.Null(Apply("new.stk", book).SkillPoints);
        foreach (var path in new[] { stock, "new.stk" })
        {
            var result = Apply(path, book, Flag("[server skill points]", 12, 3));
            Assert.True(result.IsReadable);
            Assert.Equal(12, result.SkillPoints?.Sp);
            Assert.Equal(3, result.SkillPoints?.Tp);
        }
    }

    [Fact]
    public void Bad_declaration_does_not_fall_back_to_stock()
    {
        var book = Potion with { StackableType = "[etc]" };
        const string tag = "[server skill points]";
        PvfSection[][] cases = [
            [Flag(tag)], [Flag(tag, 5)], [Flag(tag, 1, 2, 3)], [Flag(tag, 0, 0)], [Flag(tag, -1, 2)],
            [Flag(tag, 65536, 0)], [Flag(tag, 5, 0), Flag(tag, 5, 0)],
            [Flag(tag, 5, 0), Flag("[server prevent weakness]")],
            [new(tag, [new(PvfTokenKind.QuotedString, 5), new(PvfTokenKind.Int32, 0)])],
        ];
        foreach (var flags in cases)
        {
            var result = Apply("stackable/book_skill1.stk", book, flags);
            Assert.False(result.IsReadable);
            Assert.Null(result.SkillPoints);
        }
    }

    [Fact]
    public void Potion_flags_require_their_native_prerequisites_and_support_explicit_zero()
    {
        var exp = Potion with { ExpBonusRate = 2 };
        const string tag = "[server persist experience]";
        Assert.True(Apply("new.stk", exp, Flag(tag)).PersistExperience);
        Assert.False(Apply("stackable/chn_490003405.stk", exp, Flag(tag, 0)).PersistExperience);
        Assert.False(Apply("new.stk", exp, Flag(tag, 2)).IsReadable);
        Assert.False(Apply("new.stk", Potion, Flag(tag)).IsReadable);
        Assert.False(Apply("new.stk", exp with { CooltimeGroup = 1 }, Flag(tag)).IsReadable);
        Assert.True(Apply("new.stk", Potion, Flag("[server prevent weakness]", 1)).PreventsWeakness);
        Assert.False(Apply("new.stk", exp, Flag("[server prevent weakness]")).IsReadable);
        Assert.True(Apply("new.stk", Potion, Flag("[server client effect]")).ClientOnlyEffect);
        Assert.False(Apply("new.stk", Potion with { Action = "[repair equipment]" }, Flag("[server client effect]")).IsReadable);
    }

    [Fact]
    public void Grade_is_explicit_and_conflicts_disable_the_coupon()
    {
        const string tag = "[server quest clear grade]";
        var legacy = Flag(tag, 2);
        Assert.Equal(QuestGrade.Side, PvfStackableExtensions.Grade(PvfStackableExtensions.Resolve([], legacy)));
        Assert.Equal(QuestGrade.Epic, PvfStackableExtensions.Grade(PvfStackableExtensions.Resolve([Flag(tag, 1)], legacy)));
        Assert.Null(PvfStackableExtensions.Grade(PvfStackableExtensions.Resolve([Flag(tag, 3)], legacy)));
        Assert.Null(PvfStackableExtensions.Grade(PvfStackableExtensions.Resolve([Flag(tag, 2), Flag(tag, 1)], legacy)));
    }
}
