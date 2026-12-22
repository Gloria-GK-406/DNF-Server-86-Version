using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Quests;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Inventory;
using Dfo.Server.Protocol.Game.QuestCompletion;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Quests;

public sealed class OrdinaryDailyQuestTests
{
    private const ushort Quest = 20570;
    private const ushort OtherQuest = 2683;
    private const int Material = 5000;
    private const int Reward = 2000;

    [Fact]
    public async Task Finishing_a_daily_hides_it_and_refuses_acceptance_until_the_configured_reset()
    {
        var clock = new QuestClock();
        using var shop = CreateShop(clock);
        await shop.Seed(3, Material, 75);
        var commands = new QuestTestCommands(shop);

        Assert.Contains(Quest, await Offers(shop, 1));
        Assert.True((await commands.SendAsync(new QuestAcceptTestInput(new(1), new(1), Quest))).Accepted);
        Assert.False((await Finish(commands, 2)).Finished);
        Assert.Equal(75, shop.Count(Material));
        Assert.Equal(0, shop.Count(Reward));

        Assert.True((await Finish(commands)).Finished);
        Assert.DoesNotContain(Quest, await Offers(shop, 1));
        Assert.Contains(OtherQuest, await Offers(shop, 1));
        Assert.Contains(Quest, await Offers(shop, 2));
        Assert.False((await commands.SendAsync(new QuestAcceptTestInput(new(1), new(1), Quest))).Accepted);
        Assert.False((await Finish(commands)).Finished);
        Assert.Equal(50, shop.Count(Material));
        Assert.Equal(1, shop.Count(Reward));

        var path = new SqliteConnectionStringBuilder(shop.Services.GetRequiredService<SqliteDatabase>().ConnectionString).DataSource;
        using var reopened = new SqliteDatabase(path, shop.Services.GetRequiredService<IDomainTransactionAccessor>());
        var freshDailies = new OrdinaryDailyQuestDomainService(new SqliteCharacterDailyCounterTable(reopened),
            shop.Services.GetRequiredService<IDailyResetRuleService>(), clock,
            shop.Services.GetRequiredService<QuestRuleParticipants>());
        Assert.Contains(Quest, await freshDailies.ReadCompletedAsync(new(1), default));

        clock.Now = clock.Now.AddSeconds(1);
        Assert.Empty(await freshDailies.ReadCompletedAsync(new(1), default));
        Assert.Contains(Quest, await Offers(shop, 1));
        Assert.True((await commands.SendAsync(new QuestAcceptTestInput(new(1), new(1), Quest))).Accepted);
        Assert.True((await Finish(commands)).Finished);
        Assert.Equal(25, shop.Count(Material));
        Assert.Equal(2, shop.Count(Reward));
    }

    [Fact]
    public async Task A_carried_daily_survives_reset_and_only_a_successful_finish_uses_the_new_day()
    {
        var clock = new QuestClock();
        using var shop = CreateShop(clock);
        var commands = new QuestTestCommands(shop);
        var accept = new QuestAcceptTestInput(new(1), new(1), Quest);

        Assert.True((await commands.SendAsync(accept)).Accepted);
        Assert.False((await Finish(commands)).Finished);
        Assert.True((await commands.SendAsync(new QuestGiveUpTestInput(new(1), new(1), Quest))).GivenUp);
        Assert.Contains(Quest, await Offers(shop, 1));
        Assert.True((await commands.SendAsync(accept)).Accepted);

        clock.Now = clock.Now.AddSeconds(1);
        Assert.DoesNotContain(Quest, await Offers(shop, 1));
        Assert.Equal(1, shop.Scalar("SELECT COUNT(*) FROM character_active_quests WHERE character_id=1 AND quest_id=20570"));
        await shop.Seed(3, Material, 50);
        Assert.True((await Finish(commands)).Finished);
        Assert.False((await commands.SendAsync(accept)).Accepted);
        Assert.Equal(25, shop.Count(Material));
        Assert.Equal(1, shop.Count(Reward));
    }

    [Fact]
    public async Task Settlement_failure_rolls_back_the_claim_and_a_stale_carried_quest_cannot_pay_twice()
    {
        using var shop = CreateShop(new QuestClock());
        await shop.Seed(3, Material, 50);
        var commands = new QuestTestCommands(shop);
        Assert.True((await commands.SendAsync(new QuestAcceptTestInput(new(1), new(1), Quest))).Accepted);
        shop.Sql("""
            CREATE TRIGGER fail_daily_clear BEFORE INSERT ON character_invisible_flags
            WHEN NEW.slot_index=20570 BEGIN SELECT RAISE(ABORT,'test daily settlement failure'); END
            """);

        var error = await Assert.ThrowsAsync<SqliteException>(() => Finish(commands).AsTask());
        Assert.Contains("test daily settlement failure", error.Message);
        Assert.Equal(50, shop.Count(Material));
        Assert.Equal(0, shop.Count(Reward));
        Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM character_daily_counters WHERE counter_key='quest.daily-completion:20570'"));
        shop.Sql("DROP TRIGGER fail_daily_clear");
        Assert.True((await Finish(commands)).Finished);

        // A carried row from before the restriction must still go through the settlement guard.
        shop.Sql("INSERT INTO character_active_quests(character_id,slot,quest_id,trigger_value) VALUES(1,0,20570,0)");
        Assert.False((await Finish(commands)).Finished);
        Assert.Equal(25, shop.Count(Material));
        Assert.Equal(1, shop.Count(Reward));
    }

    private static ShopFixture CreateShop(QuestClock clock)
    {
        var rules = new OrdinaryQuestEffectTests.Rules();
        rules.Quest = rules.Quest with
        {
            QuestId = Quest,
            Grade = QuestGrade.Daily,
            ObjectiveTypeCode = "seeking",
            SeekingItems = [new SeekingItemRequirement(Material, 25)],
            ItemRewards = new([new QuestItemRewardRule(Reward, 1)], [], false, 0),
        };
        rules.Others.Add(rules.Quest with { QuestId = OtherQuest });
        return new(true, services =>
        {
            services.AddSingleton<IQuestContentRuleService>(rules);
            services.AddSingleton<TimeProvider>(clock);
        });
    }

    private static Task<int[]> Offers(ShopFixture shop, int character) => TestGameplay.RunAsync(shop.Services, async () =>
        (await shop.Services.GetRequiredService<IQuestQueryDomainService>().ReadAvailableAsync(new(1), new(character), default))
            .Quests.Select(quest => quest.QuestId).ToArray());

    private static ValueTask<QuestFinishOutcome> Finish(
        QuestTestCommands commands, ushort count = 1) => commands.SendAsync(new QuestFinishTestInput(new(1), new(1), Quest, ushort.MaxValue, count, 0));

    private sealed class QuestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 21, 21, 59, 59, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
