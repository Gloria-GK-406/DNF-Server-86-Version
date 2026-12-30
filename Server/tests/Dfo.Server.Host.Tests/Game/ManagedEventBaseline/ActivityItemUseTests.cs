using System.Buffers.Binary;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.Bingo;
using Dfo.Server.Protocol.Game.EntryInventory;
using Dfo.Server.Protocol.Game.QuestClearCoupon;
using Dfo.Server.Protocol.Game.SelectCharacter.Entry;
using Dfo.Server.Protocol.Game.UseStackable;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Host.Tests.Game.ManagedEventBaseline;

[Trait("Category", "Integration")]
public sealed class ActivityItemUseTests
{
    private const int Potion = 490001021;
    private const int Leaf = 490001020;
    private const int Box = 10000104;
    private static readonly ItemUseRule Ordinary = new(true, 0, 0, 1, ItemJobRestriction.Any, ItemPlaceRestriction.Anywhere);
    private static readonly ItemUseRule Limited = Ordinary with
    {
        DailyLimit = 2, CooldownMilliseconds = 10000, CooldownMaintenance = new(true, true, true),
    };

    private static IEnumerable<(ItemUseRule Rule, ItemUseStatus Failure)> Restrictions()
    {
        yield return (Ordinary with { MinimumLevel = 99 }, ItemUseStatus.LevelTooLow);
        yield return (Ordinary with { MaximumLevel = 0 }, ItemUseStatus.LevelTooHigh);
        yield return (Ordinary with { Jobs = new(false, [QuestJobRequirement.DemonicLancer]) }, ItemUseStatus.JobMismatch);
        yield return (Ordinary with { Places = new(false, [ItemUsePlace.Dungeon]) }, ItemUseStatus.PlaceNotAllowed);
        yield return (Ordinary with { HasUnreadableDeclaration = true }, ItemUseStatus.NotAUsableItem);
        yield return (Ordinary with { IsConsumedOnUse = false }, ItemUseStatus.NotAUsableItem);
        yield return (Ordinary with { ClientOnlyEffect = true }, ItemUseStatus.NotAUsableItem);
        yield return (Ordinary with { GrantsReviveCoin = true }, ItemUseStatus.NotAUsableItem);
        yield return (Ordinary with { ConsumeItems = [(Leaf, 1)] }, ItemUseStatus.NotAUsableItem);
        yield return (Ordinary with { PreventsWeakness = true, EffectDurationMilliseconds = 60000 }, ItemUseStatus.NotAUsableItem);
    }

    [PvfFact]
    public async Task Cultivation_checks_the_potion_at_both_entries_but_a_passive_leaf_is_only_a_cost()
    {
        var rules = new ActivityRules();
        await using var server = await ServerAsync(rules);
        await OpenAsync(server, 2334);
        await server.SelectCharacterAsync();
        await server.GrantActivityItemAsync(Leaf, 4);
        await server.GrantActivityItemAsync(Potion, 2);
        var leaf = await server.BeanstalkItemSlotAsync(Leaf, 4);
        var slot = await server.BeanstalkItemSlotAsync(Potion, 2);
        foreach (var (rule, _) in Restrictions())
        {
            rules.Active = rule;
            Assert.False(await server.FeedBeanstalkAsync(slot));
            Assert.False(await server.UseBeanstalkStackableAsync(slot));
            Assert.Equal(0, await server.BeanstalkStageAsync());
            Assert.Equal(slot, await server.BeanstalkItemSlotAsync(Potion, 2));
        }
        Assert.False(await server.FeedBeanstalkAsync(leaf));
        Assert.False(await server.UseBeanstalkStackableAsync(leaf));
        Assert.Equal(leaf, await server.BeanstalkItemSlotAsync(Leaf, 4));
        Assert.True(await server.CompoundBeanstalkAsync(Potion, 1, byProduct: true));
        Assert.Equal(slot, await server.BeanstalkItemSlotAsync(Potion, 3));

        rules.Active = Limited;
        Assert.True(await server.FeedBeanstalkAsync(slot));
        Assert.False(await server.UseBeanstalkStackableAsync(slot));
        Assert.Equal(1, await server.BeanstalkStageAsync());
        Assert.Equal(1, await server.ActivityUsesAsync(Potion));
        Assert.Equal(slot, await server.BeanstalkItemSlotAsync(Potion, 2));
        server.Now = server.Now.AddSeconds(11);
        Assert.True(await server.UseBeanstalkStackableAsync(slot, repeat: true));
        server.Now = server.Now.AddSeconds(11);
        Assert.False(await server.FeedBeanstalkAsync(slot));
        Assert.Equal(2, await server.BeanstalkStageAsync());
        Assert.Equal(2, await server.ActivityUsesAsync(Potion));
        Assert.Equal(slot, await server.BeanstalkItemSlotAsync(Potion, 1));
        server.Now = server.Now.AddDays(1);
        Assert.True(await server.FeedBeanstalkAsync(slot));
        Assert.Equal(3, await server.BeanstalkStageAsync());
        Assert.Equal(1, await server.ActivityUsesAsync(Potion));
    }

    [PvfFact]
    public async Task Bingo_menu_action_55_and_ordinary_use_share_the_box_restrictions_and_single_debit()
    {
        var rules = new ActivityRules();
        await using var server = await ServerAsync(rules);
        await OpenAsync(server, 9696);
        await server.SelectCharacterAsync();
        server.BindActivityConnection();
        await server.GrantActivityItemAsync(Box, 3);
        var slot = await server.BeanstalkItemSlotAsync(Box, 3);
        var original = await server.BingoMarksAsync();
        foreach (var (rule, failure) in Restrictions())
        {
            rules.Active = rule;
            Assert.False(await server.OpenBingoMenuAsync());
            Assert.False(await server.BingoActionAsync(slot));
            Assert.Equal(failure, await server.UseActivityStackableAsync(slot, Box));
            Assert.Equal(slot, await server.BeanstalkItemSlotAsync(Box, 3));
            Assert.Equal(original, await server.BingoMarksAsync());
        }
        rules.Active = Limited;
        Assert.True(await server.OpenBingoMenuAsync());
        Assert.False(await server.BingoActionAsync(slot));
        Assert.Equal(ItemUseStatus.OnCooldown, await server.UseActivityStackableAsync(slot, Box));
        Assert.Equal(1, await server.ActivityUsesAsync(Box));
        Assert.Equal(slot, await server.BeanstalkItemSlotAsync(Box, 2));
        server.Now = server.Now.AddSeconds(11);
        Assert.True(await server.BingoActionAsync(slot));
        server.Now = server.Now.AddSeconds(11);
        Assert.False(await server.OpenBingoMenuAsync());
        Assert.Equal(ItemUseStatus.DailyLimitReached, await server.UseActivityStackableAsync(slot, Box));
        Assert.Equal(2, await server.ActivityUsesAsync(Box));
        Assert.Equal(slot, await server.BeanstalkItemSlotAsync(Box, 1));
        // This box expires at the next daily reset, even though its use quota has reset.
        server.Now = server.Now.AddDays(1);
        Assert.False(await server.OpenBingoMenuAsync());
        Assert.False(await server.BingoActionAsync(slot));
        Assert.Equal(slot, await server.BeanstalkItemSlotAsync(Box, 1));
    }

    private static Task<ManagedEventBaselineHost> ServerAsync(ActivityRules rules) =>
        ManagedEventBaselineHost.StartAsync(raidChannel: false, configureServices: services =>
        {
            ManagedEventBaselineHost.RegisterIsolatedSelection(services);
            services.AddSessionEntryParticipant<ContainerLeaseEntryParticipant>();
            services.AddSingleton<IItemUseRuleDefinitionSource>(rules);
        }, realArchive: new PvfContentOptions().ResolveArchivePath()!);

    private static async Task OpenAsync(ManagedEventBaselineHost server, int eventId)
    {
        await server.SeedPlayerAsync();
        using var configured = await server.ChangeAsGmAsync(new(eventId, 0, "configure", "Activity", "Activity",
            "", "", "", server.Now.AddHours(-1), server.Now.AddDays(2)));
        Assert.True(configured.IsSuccessStatusCode, await configured.Content.ReadAsStringAsync());
        using var enabled = await server.ChangeAsGmAsync(new(eventId, 1, "enable"));
        Assert.True(enabled.IsSuccessStatusCode, await enabled.Content.ReadAsStringAsync());
    }

    private sealed class ActivityRules : IItemUseRuleDefinitionSource
    {
        public ItemUseRule Active { get; set; } = Ordinary;
        public ValueTask<ItemUseRule?> GetAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult<ItemUseRule?>(itemId switch
            {
                Potion => Active with { Action = "[compound item]", StackableType = "[waste]" },
                Box => Active with { Action = "[bingo]", StackableType = "[etc]" },
                Leaf => Ordinary with { Action = "[compound item]", StackableType = "[waste]", MinimumLevel = 99 },
                _ => null,
            });
    }
}

internal sealed partial class ManagedEventBaselineHost
{
    internal void BindActivityConnection()
    {
        // Explicit stackable acknowledgements require the exact connection used by the command.
        outbound.Connections.Remove(Connection.ConnectionId);
        outbound.Connections.Add(Connection);
    }

    internal async Task GrantActivityItemAsync(int id, int count) =>
        _ = await WriteAsync(() => Get<IItemGrantDomainService>().GrantAllAsync(Session.CharacterId, id, count, default));

    internal async Task<int> ActivityUsesAsync(int id) =>
        (await Get<IConsumableStateDomainService>().UsageAsync(Session.CharacterId, id, default))?.UsedCount ?? 0;

    internal async Task<byte[]> BingoMarksAsync() =>
        (await Get<IBingoNativeDomainService>().ViewAsync(Session, Now, default))!.Progress.Marks;

    internal Task<bool> OpenBingoMenuAsync() =>
        Get<ICommandBus>().SendAsync(new BingoNativeCommand(new(Connection),
            new(BeanstalkMetadata(0x034F), ClientMessageType.GameBingoMark, BingoNativeAction.Open, 0))).AsTask();

    internal Task<bool> BingoActionAsync(ushort slot)
    {
        var body = new byte[19];
        BinaryPrimitives.WriteUInt16LittleEndian(body, slot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7), 55);
        var metadata = BeanstalkMetadata(0x0204) with { InboundOrdinal = beanstalkSequence, SequenceIsFresh = true };
        var request = QuestClearCouponPayloadCodec.Decode(metadata.WithRawBody(body), body);
        return Get<ICommandBus>().SendAsync(new GameQuestClearCouponCommand(new(Connection), request)).AsTask();
    }

    internal async Task<ItemUseStatus> UseActivityStackableAsync(ushort slot, int itemId)
    {
        var body = new byte[11];
        BinaryPrimitives.WriteUInt16LittleEndian(body, slot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(7), itemId);
        var metadata = BeanstalkMetadata(0x002C) with { InboundOrdinal = beanstalkSequence, SequenceIsFresh = true };
        var request = new UseStackableRequest(metadata.WithRawBody(body), new(InventoryContainerType.Main, slot), 0, itemId);
        return (await Get<ICommandBus>().SendAsync(new GameUseStackableCommand(new(Connection), request))).Status;
    }
}
