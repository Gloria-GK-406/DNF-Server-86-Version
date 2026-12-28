using System.Buffers.Binary;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Quests;

/// <summary>CMD 0x0315 from the raw frame through the dispatcher, the settlement and SQLite to the encoded answer.</summary>
public sealed class ScenarioQuestClearFlowTests
{
    private const int Target = 2001;
    private const int Other = 2002;
    private const int QuestItem = 2000;
    private const int QuestTab = 177;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_outgrown_main_quest_is_marked_cleared_without_reward(bool accepted)
    {
        using var f = Create();
        if (accepted) f.Sql($"INSERT INTO character_active_quests VALUES(1,0,{Target},3); INSERT INTO character_quest_notify_selections VALUES(1,0,{Target})");
        f.Sql($"INSERT INTO character_active_quests VALUES(1,1,{Other},2)");
        await f.Seed(QuestTab, QuestItem, 12);
        var before = Standing(f);

        await Send(f, Target);

        Assert.Equal(1, Mark(f, Target));
        Assert.Equal(Other, f.Scalar("SELECT quest_id FROM character_active_quests WHERE character_id=1"));
        Assert.Equal(0, f.Scalar("SELECT count(*) FROM character_quest_notify_selections WHERE character_id=1"));
        Assert.Equal(before, Standing(f));
        // An offered quest never handed anything out, so only an accepted one gives its items back.
        Assert.Equal(accepted ? 5 : 12, f.Count(QuestItem));
        Assert.Equal(accepted ? new ushort[] { 0x000E, 0x023F, 0x0164, 0x0015 } : [0x023F, 0x0164, 0x0015],
            f.Sender.Outbound.Frames.Select(Type));
    }

    [Fact]
    public async Task Materials_outside_the_quest_tab_are_not_collected()
    {
        using var f = Create();
        f.Sql($"INSERT INTO character_active_quests VALUES(1,0,{Target},3)");
        await f.Seed(121, QuestItem, 300);

        await Send(f, Target);

        Assert.Equal(1, Mark(f, Target));
        Assert.Equal(300, f.Count(QuestItem));
    }

    public static TheoryData<string> Refusals => ["at level", "side", "event", "career reward", "story book", "prerequisite", "unknown", "cleared"];

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task An_ineligible_quest_changes_nothing_and_is_not_answered(string reason)
    {
        using var f = Create(quest => reason switch
        {
            "at level" => quest with { RequiredLevel = new LevelRange(20, 99) },
            "side" => quest with { Grade = QuestGrade.Side },
            "event" => quest with { IsEventOnly = true },
            "career reward" => quest with { Rewards = [new(QuestRewardKind.GrowType, [1])] },
            "story book" => quest with { IsStoryBookChapter = true },
            "prerequisite" => quest with { CompletedQuestPrerequisiteGroups = [[1999]] },
            _ => quest,
        });
        // An unmet prerequisite only matters while the quest has not been accepted.
        if (reason is not ("prerequisite" or "cleared")) f.Sql($"INSERT INTO character_active_quests VALUES(1,0,{Target},3)");
        if (reason == "cleared") f.Sql($"INSERT INTO character_invisible_flags VALUES(1,{Target},2)");
        await f.Seed(QuestTab, QuestItem, 12);
        var carried = f.Scalar("SELECT count(*) FROM character_active_quests WHERE character_id=1");

        await Send(f, reason == "unknown" ? uint.MaxValue : Target);

        Assert.Equal(reason == "cleared" ? 2 : 0, Mark(f, Target));
        Assert.Equal(carried, f.Scalar("SELECT count(*) FROM character_active_quests WHERE character_id=1"));
        Assert.Equal(12, f.Count(QuestItem));
        Assert.Empty(f.Sender.Outbound.Frames);
    }

    private static ShopFixture Create(Func<QuestDefinition, QuestDefinition>? change = null)
    {
        var rules = new OrdinaryQuestEffectTests.Rules();
        var quest = rules.Quest with
        {
            RequiredLevel = new LevelRange(19, 99), ObjectiveTypeCode = "seeking", GoldMultiplier = 100,
            SeekingItems = [new(QuestItem, 12)],
        };
        rules.Quest = change?.Invoke(quest) ?? quest;
        rules.Others.Add(quest with { QuestId = Other, SeekingItems = [new(QuestItem, 5)] });
        var f = new ShopFixture(true, services => services.AddSingleton<IQuestContentRuleService>(rules));
        f.SetLevel(20);
        f.Sql("INSERT INTO character_condition(character_id,pc_room_state) VALUES(1,0); INSERT INTO character_pvp_record(character_id) VALUES(1); INSERT INTO character_pvp_skill_state(character_id) VALUES(1); INSERT INTO character_settings(character_id) VALUES(1); INSERT INTO character_expert_job(character_id) VALUES(1)");
        return f;
    }

    private static ValueTask Send(ShopFixture f, uint quest)
    {
        var body = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(body, quest);
        return EffectRequestTransport.SendRaw(f, new(1, 0x0315, 0, 7), body);
    }

    private static (int Experience, int Gold, int Items) Standing(ShopFixture f) =>
        (f.Scalar("SELECT exp FROM characters WHERE character_id=1"),
            f.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=1"),
            f.Scalar($"SELECT count(*) FROM item_slots WHERE owner_scope='character' AND owner_id=1"));
    private static int Mark(ShopFixture f, int quest) =>
        f.Scalar($"SELECT COALESCE(MAX(flag_value),0) FROM character_invisible_flags WHERE character_id=1 AND slot_index={quest}");
    private static ushort Type(byte[] frame) => BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1));
}
