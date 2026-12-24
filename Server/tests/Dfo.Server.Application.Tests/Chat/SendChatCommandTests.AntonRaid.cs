using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.AntonRaid;
using Dfo.Server.Protocol.Game.DungeonClear;
using Dfo.Server.Protocol.Game.SendChat;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Chat;

public sealed partial class SendChatCommandTests
{
    private const int AntonTestDungeonId = 210;
    private const uint AntonTestHitSymbol = 10;
    private static readonly TownAreaKey AntonRaidArea = new(1, 19, 0);

    [Theory]
    [InlineData(3)]
    [InlineData(2)]
    [InlineData(52)]
    [InlineData(53)]
    public async Task Plain_clear_text_in_area_party_raid_and_raid_leader_channels_is_ordinary_chat_even_with_legacy_switch_set(byte mode)
    {
        var previousLabAccounts = Environment.GetEnvironmentVariable("ANTON_LAB_ACCOUNTS");
        try
        {
            using var w = CreateAntonRaidChatWorld();
            var partner = w.Add(2, FirstChannel, AntonRaidArea);
            Environment.SetEnvironmentVariable("ANTON_LAB_ACCOUNTS", $"{w.Speaker.AccountId.Value},{partner.AccountId.Value}");

            var (raidNumber, run) = await EnterActiveAntonRaidSortieAsync(w, partner);

            await w.SendAsync(w.Speaker, Chat(mode, "clear"));

            Assert.DoesNotContain(w.AllMessages, message => message is SendChatRefusal or EnableClearDungeonNotification);
            var ownLine = Assert.IsType<ChatLineMessage>(Assert.Single(w.MessagesFor(w.Speaker)));
            Assert.Equal(mode, ownLine.Mode);
            Assert.Equal(w.Speaker.WireUserId, ownLine.SenderUserId);
            Assert.Equal("clear"u8.ToArray(), ownLine.Text);

            var partnerMessages = w.MessagesFor(partner);
            ChatLineMessage partnerLine;
            if (mode is 52 or 53)
            {
                Assert.Equal(2, partnerMessages.Count);
                Assert.IsType<CurrentUserStateMessage>(partnerMessages[0]);
                partnerLine = Assert.IsType<ChatLineMessage>(partnerMessages[1]);
            }
            else
            {
                partnerLine = Assert.IsType<ChatLineMessage>(Assert.Single(partnerMessages));
            }
            Assert.Equal(mode, partnerLine.Mode);
            Assert.Equal(w.Speaker.WireUserId, partnerLine.SenderUserId);
            Assert.Equal("clear"u8.ToArray(), partnerLine.Text);

            var runs = w.Fixture.Services.GetRequiredService<IDungeonRunQueryDomainService>();
            var raids = w.Fixture.Services.GetRequiredService<IAntonRaidDomainService>();
            var settlements = w.Fixture.Services.GetRequiredService<IAntonRaidRewardSettlementDomainService>();
            var liveRun = Assert.IsType<DungeonRunState>(runs.Find(w.Speaker.CharacterId));
            Assert.Equal(run.RunId, liveRun.RunId);
            Assert.False(liveRun.ClearOpen);
            Assert.False(liveRun.IsSettled);

            var raid = Assert.IsType<AntonRaidRecruitmentSnapshot>(raids.Find(1, raidNumber));
            Assert.Equal(AntonRaidStage.Attacking, raid.Stage);
            var combat = Assert.IsType<AntonRaidCombatSnapshot>(raids.CombatSnapshot(w.Speaker));
            Assert.Equal(AntonRaidMapStatus.Open, combat.Maps[AntonTestDungeonId]);
            Assert.Equal(0u, combat.Symbols.GetValueOrDefault(AntonTestHitSymbol));
            Assert.Null(raids.PhaseOutcome(combat.Instance, combat.Phase));
            Assert.Null(raids.SettlementOf(w.Speaker));
            Assert.Null(settlements.Find(combat.Instance, combat.Phase));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTON_LAB_ACCOUNTS", previousLabAccounts);
        }
    }

    [Fact]
    public async Task Raid_and_raid_leader_channels_keep_permission_and_delivery_rules_for_clear_text()
    {
        var previousLabAccounts = Environment.GetEnvironmentVariable("ANTON_LAB_ACCOUNTS");
        try
        {
            using var w = CreateAntonRaidChatWorld();
            var partner = w.Add(2, FirstChannel, AntonRaidArea);
            Environment.SetEnvironmentVariable("ANTON_LAB_ACCOUNTS", $"{w.Speaker.AccountId.Value},{partner.AccountId.Value}");

            var (_, run) = await EnterActiveAntonRaidSortieAsync(w, partner);

            // Non-leader sending to raid leader channel (mode 53) is still refused.
            await w.SendAsync(partner, Chat(53, "clear"));
            Assert.IsType<SendChatRefusal>(Assert.Single(w.MessagesFor(partner)));
            Assert.Empty(w.MessagesFor(w.Speaker));

            // Non-leader sending to raid channel (mode 52) is delivered as normal raid chat without clearing.
            await w.SendAsync(partner, Chat(52, "clear"));
            var speakerMessages = w.MessagesFor(w.Speaker);
            Assert.Equal(2, speakerMessages.Count);
            Assert.IsType<CurrentUserStateMessage>(speakerMessages[0]);
            var deliveredToLeader = Assert.IsType<ChatLineMessage>(speakerMessages[1]);
            Assert.Equal((byte)52, deliveredToLeader.Mode);
            Assert.Equal(partner.WireUserId, deliveredToLeader.SenderUserId);
            Assert.Equal("clear"u8.ToArray(), deliveredToLeader.Text);

            var partnerOwn = Assert.IsType<ChatLineMessage>(w.MessagesFor(partner)[^1]);
            Assert.Equal((byte)52, partnerOwn.Mode);
            Assert.Equal("clear"u8.ToArray(), partnerOwn.Text);

            var runs = w.Fixture.Services.GetRequiredService<IDungeonRunQueryDomainService>();
            var raids = w.Fixture.Services.GetRequiredService<IAntonRaidDomainService>();
            var liveRun = Assert.IsType<DungeonRunState>(runs.Find(w.Speaker.CharacterId));
            Assert.Equal(run.RunId, liveRun.RunId);
            Assert.False(liveRun.ClearOpen);
            Assert.False(liveRun.IsSettled);
            Assert.Null(raids.SettlementOf(w.Speaker));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTON_LAB_ACCOUNTS", previousLabAccounts);
        }
    }

    private static ChatWorld CreateAntonRaidChatWorld() => new(services =>
    {
        services.AddSingleton<Dfo.Server.Abstractions.Sessions.ISelectedCharacterCurrentViewDomainService, AntonRaidChatViews>();
        services.AddSingleton<IAntonRaidContentSource>(new SingleClearAntonRaidChatContent());
        services.AddSingleton<IDungeonEntryMaterialsDomainService>(new FreeAntonRaidMaterials());
        services.AddSingleton<IDungeonAdmissionDomainService>(TestRequired.Absent<IDungeonAdmissionDomainService>(
            (method, args) => method.Name == nameof(IDungeonAdmissionDomainService.ExecuteAsync)
                ? ((Func<IDungeonAdmissionReceipt, CancellationToken, ValueTask<DungeonEntryAttempt>>)args![2]!)(
                    new EmptyReceipt(), (CancellationToken)args[3]!)
                : null));
        services.AddSingleton<IDungeonStructureRuleService>(TestRequired.Absent<IDungeonStructureRuleService>((method, args) =>
        {
            if (method.Name != nameof(IDungeonStructureRuleService.ResolveAsync))
                return null;
            var dungeonId = (int)args![0]!;
            var boss = new MazeCell(0, 0);
            var layout = new DungeonLayout(
                dungeonId, 0, 1, 1, boss, boss, 9001, 1,
                new Dictionary<MazeCell, DungeonCellDefinition> { [boss] = DungeonCellDefinition.Fixed(9001) },
                BasisLevel: 85, ConsumesFatigue: false);
            return ValueTask.FromResult<DungeonLayout?>(layout);
        }));
        services.AddSingleton<IDungeonVisitDomainService>(provider =>
        {
            var runs = provider.GetRequiredService<IDungeonRunEntryDomainService>();
            var clock = provider.GetRequiredService<TimeProvider>();
            return TestRequired.Absent<IDungeonVisitDomainService>((method, args) =>
            {
                if (method.Name != nameof(IDungeonVisitDomainService.EnterGrantedPartyAsync))
                    return null;
                var participants = (IReadOnlyList<DungeonRunParticipant>)args![0]!;
                var layout = (DungeonLayout)args[1]!;
                var facts = (DungeonEntryFacts)args[2]!;
                var seed = DungeonCellSeed.CompleteEmpty(layout.StartCell, layout.StartRoomMapId);
                var change = runs.PreparePartyEntry(participants, layout, facts.Difficulty, seed, DungeonRunId.New(), clock.GetUtcNow());
                var visits = participants.ToDictionary(
                    member => member.CharacterId,
                    _ => new DungeonRoomVisit(change.Run, true, [], [], 1));
                return ValueTask.FromResult(DungeonEntryAttempt.Accepted(new DungeonPartyEntry(layout, visits, change)));
            });
        });
    });

    private sealed class AntonRaidChatViews : Dfo.Server.Abstractions.Sessions.ISelectedCharacterCurrentViewDomainService
    {
        public async ValueTask<SelectCharacterResult?> TryLoadAsync(SelectedSessionIdentity session, CancellationToken ct)
        {
            var baseline = await Characters.CharacterEntryInventoryTests.CreateLifecycleResultAsync(session.AccountId, session.CharacterId.Value, 0);
            return baseline with
            {
                CharacterEntry = baseline.CharacterEntry with
                {
                    Public = baseline.CharacterEntry.Public with { Identity = new(0, 0, 0) },
                },
            };
        }
    }

    private sealed class EmptyReceipt : IDungeonAdmissionReceipt
    {
        public ImmutableArray<IDungeonAdmissionPermit> Permits => [];
        public IReadOnlyList<DungeonEntryInventoryChange> InventoryChanges => [];
    }

    private static async Task<(uint RaidNumber, DungeonRunState Run)> EnterActiveAntonRaidSortieAsync(
        ChatWorld w, SelectedSessionIdentity partner)
    {
        var services = w.Fixture.Services;
        var raids = services.GetRequiredService<IAntonRaidDomainService>();
        var runs = services.GetRequiredService<IDungeonRunEntryDomainService>();
        var towns = services.GetRequiredService<ITownAreaDomainService>();
        var parties = services.GetRequiredService<IPartyService>();
        var scope = services.GetRequiredService<DomainTransactionScope>();

        return await TestGameplay.RunAsync(services, async () =>
        {
            var position = new CharacterPositionState(AntonRaidArea.TownId, AntonRaidArea.AreaId, 100, 200, 0);
            towns.Enter(new TownAreaMember(w.Speaker, AntonRaidArea, position, true));

            var leaderMember = new AntonRaidMember(w.Speaker, "shop1"u8.ToArray(), 0, 12, 86);
            var partnerMember = new AntonRaidMember(partner, "chat2"u8.ToArray(), 0, 12, 86);
            var created = raids.Create(leaderMember, "anton-chat"u8.ToArray());
            Assert.True(created.Succeeded);
            Assert.NotNull(raids.Request(partnerMember, leaderMember));
            Assert.True(raids.Respond(w.Speaker, partner, accepted: true).Succeeded);
            Assert.True(raids.Assign(w.Speaker, w.Speaker.WireUserId, 1).Succeeded);
            Assert.True(raids.Assign(w.Speaker, partner.WireUserId, 1).Succeeded);

            await using (var startTx = scope.Begin())
            {
                Assert.True((await raids.StartAsync(w.Speaker, default)).Started);
                await startTx.CommitAsync(default);
            }

            var preparation = Assert.Single(raids.PreparationDeadlines());
            Assert.True(raids.PrepareSquad(w.Speaker, AntonRaidSquadSignal.Settings).Succeeded);
            w.Fixture.Clock.Advance(preparation.At - w.Fixture.Clock.GetUtcNow());

            await using (var finishTx = scope.Begin())
            {
                Assert.NotNull((await raids.FinishPreparationAsync(preparation, default)).AttackDeadline);
                await finishTx.CommitAsync(default);
            }

            var intent = Assert.IsType<DungeonEntryIntent>(raids.Selection(w.Speaker, AntonTestDungeonId));
            var partyKey = parties.KeyOf(w.Speaker.CharacterId);
            var party = Assert.IsType<PartyMembershipSnapshot>(parties.FindByKey(partyKey));
            var accountsByCharacter = new Dictionary<CharacterId, AccountId>
            {
                [w.Speaker.CharacterId] = w.Speaker.AccountId,
                [partner.CharacterId] = partner.AccountId,
            };
            var participants = party.Members.OrderBy(member => member.Slot)
                .Select(member => new DungeonRunParticipant(
                    accountsByCharacter[member.CharacterId], member.CharacterId, member.Slot, member.CharacterId == party.LeaderCharacterId))
                .ToArray();
            var context = new DungeonEntryContext(
                AntonTestDungeonId,
                new DungeonEntryFacts(DungeonDifficulty.Normal, [], [], intent),
                RequestMode: 0,
                PracticeMode: 0,
                participants)
            { IsRaidChannel = true };

            DungeonRunState run;
            await using (var enterTx = scope.Begin())
            {
                var attempt = await raids.EnterAsync(context, default);
                Assert.NotNull(attempt.Entry);
                run = attempt.Entry!.Visits[w.Speaker.CharacterId].Run;
                await enterTx.CommitAsync(default);
            }

            foreach (var member in new[] { w.Speaker, partner })
            {
                await using var readyTx = scope.Begin();
                var marked = Assert.IsType<DungeonEntryChange>(runs.TryMarkParticipantReady(member.CharacterId, run.RunId, run.RoomVersion)).Run;
                await raids.RegisterReadyAsync(member, marked, default);
                await readyTx.CommitAsync(default);
                run = marked;
            }

            return (created.Number, run);
        });
    }

    private sealed class SingleClearAntonRaidChatContent : IAntonRaidContentSource
    {
        public AntonRaidRules Load() => new(2, 20, TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5),
            0, 0, 10099897, 1, [TimeSpan.FromMinutes(40), TimeSpan.FromMinutes(40)])
        {
            Phases =
            [
                new([new(AntonTestDungeonId, AntonRaidMapStatus.Open, AntonTestHitSymbol, 1, 5, 4, DungeonDifficulty.Normal)],
                    [new([new(AntonRaidConditionKind.MapStatus, AntonTestDungeonId, (uint)AntonRaidMapStatus.Cleared)],
                        [new(AntonRaidActionKind.ClearPhase)])]),
                new([new(219, AntonRaidMapStatus.Open, 20, 1, 5, 4, DungeonDifficulty.Normal)],
                    [new([new(AntonRaidConditionKind.MapStatus, 219, (uint)AntonRaidMapStatus.Cleared)],
                        [new(AntonRaidActionKind.ClearPhase)])]),
            ],
        };
    }

    private sealed class FreeAntonRaidMaterials : IDungeonEntryMaterialsDomainService, IDungeonEntryMaterialPlan
    {
        public ValueTask<DungeonEntryMaterialPreparation> PrepareAsync(IReadOnlyList<DungeonRunParticipant> participants,
            IReadOnlyList<DungeonRequiredItem> requirements, CancellationToken ct) =>
            ValueTask.FromResult(new DungeonEntryMaterialPreparation(this));

        public ValueTask<IReadOnlyList<DungeonEntryInventoryChange>> ConsumeAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<DungeonEntryInventoryChange>>([]);
    }
}
