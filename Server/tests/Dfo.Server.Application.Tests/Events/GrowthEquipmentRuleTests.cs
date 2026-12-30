using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Events;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Events;

public sealed class GrowthEquipmentRuleTests
{
    [Fact]
    public async Task Moved_box_and_tickets_follow_the_declared_nonconsecutive_pairs_and_roles()
    {
        using var fixture = new Fixture("moved");
        var rules = fixture.Rules;
        Assert.Equal(701, rules.WeaponBox);
        Assert.True(rules.IsReinforcementCoupon(703));
        Assert.True(rules.IsPermanentCoupon(711));
        Assert.False(rules.IsReinforcementCoupon(10002508));
        Assert.False(rules.IsPermanentCoupon(10002509));
        Assert.Null(await rules.PairTicketTargetAsync(719, 64101, default));

        var rewards = await rules.RewardsAsync(default);
        Assert.NotNull(rewards);
        Assert.Equal(98009, rewards.WeaponPairs[64101]);
        Assert.Equal(71233, rewards.WeaponPairs[68003]);
        Assert.False(rewards.WeaponPairs.ContainsKey(100330503));
        Assert.True(rewards.PermanentWeapons.SetEquals([98009, 71233]));
        Assert.Null(await rules.PairTicketTargetAsync(711, 64101, default));
        Assert.Null(await rules.PairTicketTargetAsync(719, 64101, default));

        var progress = new GrowthEquipmentProgress(new(1), new(25), 200, 0, 0, false, false);
        var duration = rules.FindRedemption(GrowthEquipmentAction.MakePermanent, progress, rewards);
        Assert.NotNull(duration);
        Assert.Equal(711, duration.CouponItemId);
        Assert.Equal(progress with { Permanent = true, Points = 0 }, duration.Progress);
        Assert.Null(rules.FindRedemption(GrowthEquipmentAction.MakePermanent, progress with { Permanent = true }, rewards));
        Assert.Null(rules.FindRedemption(GrowthEquipmentAction.Reinforce, duration.Progress, rewards));
        var reinforcement = rules.FindRedemption(GrowthEquipmentAction.Reinforce, duration.Progress with { Points = 5 }, rewards);
        Assert.NotNull(reinforcement);
        Assert.Equal(703, reinforcement.CouponItemId);
        Assert.Equal(duration.Progress with { Reinforced = true }, reinforcement.Progress);
    }

    [Theory]
    [InlineData("missing-binding")]
    [InlineData("missing-pairs")]
    [InlineData("duplicate-source")]
    [InlineData("duplicate-target")]
    [InlineData("overlap")]
    [InlineData("wrong-action")]
    [InlineData("wrong-ticket")]
    [InlineData("wrong-level")]
    [InlineData("temporary-targets")]
    [InlineData("forbidden-upgrade")]
    [InlineData("missing-targets")]
    [InlineData("extra-target")]
    [InlineData("other-season")]
    [InlineData("not-a-weapon")]
    [InlineData("missing-template")]
    [InlineData("invalid-box-level")]
    [InlineData("invalid-box-place")]
    public async Task Incomplete_or_mixed_seasons_cannot_activate_or_bypass_the_registered_weapon(string variant)
    {
        using var fixture = new Fixture(variant);
        Assert.Equal(701, fixture.Rules.WeaponBox);
        Assert.Null(await fixture.Rules.RewardsAsync(default));
        Assert.Null(await fixture.Rules.PairTicketTargetAsync(711, 64101, default));
        Assert.Null(await fixture.Rules.PairTicketTargetAsync(719, 64101, default));
    }

    [Fact]
    public async Task Missing_event_keeps_the_marked_box_and_both_coupons_out_of_ordinary_use()
    {
        using var fixture = new Fixture("missing-event");
        var rules = fixture.Rules;
        Assert.Null(rules.WeaponBox);
        Assert.True(rules.HandlesBox(701));
        Assert.True(rules.HandlesCoupon(703));
        Assert.True(rules.HandlesCoupon(711));
        Assert.False(rules.IsReinforcementCoupon(703));
        Assert.False(rules.IsPermanentCoupon(711));
        Assert.Null(await rules.RewardsAsync(default));
        Assert.Null(await rules.PairTicketTargetAsync(711, 64101, default));
        Assert.Null(await rules.PairTicketTargetAsync(719, 64101, default));
    }

    [Theory]
    [InlineData("invalid-permanent", true, false)]
    [InlineData("invalid-reinforcement", false, true)]
    [InlineData("duplicate-binding", true, true)]
    [InlineData("conflict-binding", true, true)]
    public async Task Invalid_bindings_cannot_spend_the_remaining_coupon_as_an_ordinary_ticket(
        string variant, bool reinforcement, bool permanent)
    {
        using var fixture = new Fixture(variant, leaveSecondPairOrdinary: true);
        var rules = fixture.Rules;
        Assert.Null(await rules.RewardsAsync(default));
        Assert.False(rules.IsReinforcementCoupon(703));
        Assert.False(rules.IsPermanentCoupon(711));
        Assert.Equal(reinforcement, rules.HandlesCoupon(703));
        Assert.Equal(permanent, rules.HandlesCoupon(711));
        Assert.False(rules.HandlesCoupon(719));
        var participant = new GrowthEquipmentReinforcement(TestRequired.Absent<IGrowthEquipmentDomainService>(), rules);
        var attempt = new EquipmentReinforcementAttempt(new(new(1), new(1), new("growth"), 1, 1, 10010), default,
            new() { ItemId = 98009 }, null, null, EquipmentUpgradeKind.Reinforcement);
        Assert.Equal(!reinforcement, await participant.AcceptsMaterialAsync(attempt, new() { ItemId = 703 }, default, default));
        Assert.Null(await rules.PairTicketTargetAsync(719, 64101, default));
        Assert.Equal(71233, await rules.PairTicketTargetAsync(719, 68003, default));
        Assert.Equal(permanent ? null : 71233, await rules.PairTicketTargetAsync(711, 68003, default));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Registration_requires_the_same_uid_and_the_correct_lifetime_for_each_template()
    {
        var rewards = new GrowthEquipmentRewards(701, new(703, 711),
            new Dictionary<int, int> { [64101] = 98009 }, new HashSet<int> { 98009 });
        var now = DateTimeOffset.FromUnixTimeSeconds(10);
        var temporary = new ItemSnapshot { LegacyKind = 1, ItemId = 64101, ItemUid = new(25), ExpireTime = 30 };
        var permanent = temporary with { ItemId = 98009, ExpireTime = 0 };
        Assert.True(rewards.IsRegistered(temporary, new(25), now));
        Assert.True(rewards.IsRegistered(permanent, new(25), now));
        Assert.False(rewards.IsRegistered(temporary, new(26), now));
        Assert.False(rewards.IsRegistered(permanent, new(26), now));
        Assert.False(rewards.IsRegistered(temporary, null, now));
        Assert.False(rewards.IsRegistered(temporary with { IsMirror = true }, new(25), now));
        Assert.False(rewards.IsRegistered(temporary, new(25), now.AddSeconds(20)));
        Assert.False(rewards.IsRegistered(temporary with { ExpireTime = 0 }, new(25), now));
        Assert.False(rewards.IsRegistered(permanent with { ExpireTime = 30 }, new(25), now));
        Assert.False(rewards.IsRegistered(temporary with { ItemId = 100330503 }, new(25), now));
        Assert.False(rewards.IsRegistered(permanent with { ItemId = 100330539 }, new(25), now));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ActivityEquipmentArchive archive;
        public GrowthEquipmentRuleService Rules { get; }

        public Fixture(string variant, bool leaveSecondPairOrdinary = false)
        {
            var builder = new PvfArchiveBuilder();
            if (variant != "missing-event")
                builder.AddScript("event/chn_event", "chn_growthequipmentevent.evt").Tag("[growth equipment box index]").Int(701).End();
            builder.AddScript("stackable", "stackable.lst").Int(701).Quoted("box.stk")
                .Int(703).Quoted("fixed.stk").Int(711).Quoted("duration.stk").Int(719).Quoted("alias.stk").End();
            var box = builder.AddScript("stackable", "box.stk")
                .Tag("[stackable type]").Quoted("[booster selection]").Int(0)
                .Tag("[booster category num]").Int(1).Int(2)
                .Tag("[booster selection num]").Int(1)
                .Tag("[booster select category]").Int(0).Int(0).Tag("[equipment]").Int(64101).Int(1)
                .Int(variant == "other-season" || leaveSecondPairOrdinary ? 66001 : 68003).Int(1)
                .Tag("[/equipment]").Tag("[/booster select category]")
                .Tag("[booster select category]").Int(1).Int(0).Tag("[equipment]").Int(64101).Int(1)
                .Tag("[/equipment]").Tag("[/booster select category]");
            if (variant == "invalid-box-level") box.Tag("[minimum level]").Int(50).Tag("[maximum level]").Int(20);
            if (variant == "invalid-box-place") box.Tag("[action usable place]").Quoted("[tournament]");
            if (variant != "missing-binding")
                box.Tag("[server growth equipment rewards]").Int(variant == "invalid-reinforcement" ? 0 : 703)
                    .Int(variant == "invalid-permanent" ? 0 : 711);
            if (variant == "duplicate-binding") box.Tag("[server growth equipment rewards]").Int(703).Int(711);
            if (variant == "conflict-binding") box.Tag("[server phoenix starter box]").Int(1);
            box.End();

            var ticket = builder.AddScript("stackable", "fixed.stk").Tag("[stackable type]").Quoted("[etc]").Int(1)
                .Tag(variant == "wrong-ticket" ? "[equipment amplify reinforcement ticket]" : "[equipment reinforcement ticket]")
                .Int(variant == "wrong-level" ? 10 : 11).Int(100).Quoted("fixed").Int(-1);
            if (variant != "missing-targets")
            {
                ticket.Tag("[stackable action limit index]");
                if (variant == "temporary-targets") ticket.Int(64101).Int(68003);
                else ticket.Int(98009).Int(variant == "overlap" ? 64101 : 71233);
                if (variant == "extra-target") ticket.Int(99107);
                ticket.Tag("[/stackable action limit index]");
            }
            ticket.End();
            foreach (var file in new[] { "duration.stk", "alias.stk" })
            {
                var duration = builder.AddScript("stackable", file).Tag("[stackable type]").Quoted("[etc]").Int(0)
                    .Tag("[action type]").Quoted(variant == "wrong-action" ? "[equipment purify]" : "[change growth equipment]")
                    .Int(-1).Int(-1).Int(0).Int(9999).Int(-1).Tag("[/action type]");
                if (variant != "missing-pairs")
                    duration.Tag("[stackable action pair indexes]").Int(64101).Int(98009)
                        .Int(variant == "duplicate-source" ? 64101 : 68003)
                        .Int(variant switch { "duplicate-target" => 98009, "overlap" => 64101, _ => 71233 })
                        .Tag("[/stackable action pair indexes]");
                duration.End();
            }

            var equipment = builder.AddScript("equipment", "equipment.lst");
            foreach (var id in new[] { 64101, 68003, 98009, 71233 })
            {
                if (id == 71233 && variant == "missing-template") continue;
                equipment.Int(id).Quoted($"{id}.equ");
                var template = builder.AddScript("equipment", $"{id}.equ").Tag("[equipment type]")
                    .Quoted(id == 71233 && variant == "not-a-weapon" ? "[coat]" : "[weapon]").Int(0)
                    .Tag("[minimum level]").Int(1).Tag("[grade]").Int(67).Tag("[rarity]").Int(3)
                    .Tag("[impossible contents]").Quoted("[amplify upgrade]");
                if (variant == "forbidden-upgrade" && id == 71233) template.Quoted("[upgrade]");
                template.Tag("[/impossible contents]").End();
            }
            equipment.End();
            archive = new(builder);
            Rules = new(archive.Items, TestRequired.Absent<IDungeonDefinitionSource>(), archive.Packages,
                new PvfEquipmentReinforcementDefinitionSource(archive.Provider), new PvfStackableActionDefinitionSource(archive.Provider),
                new PvfGrowthEquipmentDefinitionSource(archive.Provider, archive.Stackables),
                new PvfEquipmentDefinitionSource(archive.Provider), archive.ItemUse);
        }

        public void Dispose() => archive.Dispose();
    }
}
