using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Tests.Characters;
using Dfo.Server.Data.Characters;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.UsageQuotas;

/// <summary>What existing databases and clients hold each quota family to: its stored key, its names and its refresh.</summary>
public sealed class UsageQuotaFamilyTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 10, 12, 0, 0, TimeSpan.FromHours(8));
    private static readonly DateOnly Day = new(2026, 10, 10);
    private static readonly CharacterId Character = new(71);

    /// <summary>Counters stored one row per key in character_daily_counters, by the exact key old databases hold.</summary>
    private static readonly (UsageQuotaFamily Family, string Name, string Stored)[] StoredCounters =
    [
        (UsageQuotaFamily.ReviveCoin, "claim", "revive_coin_daily_claim:2026-10-10"),
        (UsageQuotaFamily.RoundTable, "entries.4125", "round-table.entries.4125:2026-10-10"),
        (UsageQuotaFamily.RoundTable, "clears.4125", "round-table.clears.4125:2026-10-10"),
        (UsageQuotaFamily.AncientGate, "equipment-attempt", "ancient-gate.equipment-attempt:2026-10-10"),
        (UsageQuotaFamily.BattleshipGracia, "entry.4108", "battleship-gracia.entry.4108:2026-10-10"),
        (UsageQuotaFamily.BattleshipGracia, "reward.4111", "battleship-gracia.reward.4111:2026-10-10"),
        (UsageQuotaFamily.ThreeKingdoms, "4115", "three-kingdoms.4115:2026-10-10"),
        (UsageQuotaFamily.ThreeKingdoms, "clear.4118", "three-kingdoms.clear.4118:2026-10-10"),
        (UsageQuotaFamily.AntonConquest, "clear.1.245", "anton-conquest.clear.1.245:2026-10-10"),
        (UsageQuotaFamily.AntonConquest, "drop.1.900", "anton-conquest.drop.1.900:2026-10-10"),
        (UsageQuotaFamily.AntonConquest, "reward.1.247", "anton-conquest.reward.1.247:2026-10-10"),
        (UsageQuotaFamily.DailyBossTower, "recommended-clears", "daily-boss-tower.recommended-clears:2026-10-10"),
        (UsageQuotaFamily.DailyBossTower, "page-clears", "daily-boss-tower.page-clears:2026-10-10"),
        (UsageQuotaFamily.DailyBossTower, "page-claims", "daily-boss-tower.page-claims:2026-10-10"),
        (UsageQuotaFamily.DailyBossTower, "tower-clear", "daily-boss-tower.tower-clear:2026-10-10"),
        (UsageQuotaFamily.TreasureCity, "entries", "treasure-city.entries:2026-10-10"),
        (UsageQuotaFamily.TreasureCity, "recommended-clears", "treasure-city.recommended-clears:2026-10-10"),
        (UsageQuotaFamily.GoldSilverHorn, "entries", "gold-silver-horn.4123.entries:2026-10-10"),
        (UsageQuotaFamily.TournamentDungeon, "120", "tournament.120:2026-10-10"),
        (UsageQuotaFamily.TournamentDungeon, "122", "tournament.122:2026-10-10"),
        (UsageQuotaFamily.MoroLaboratory, "entries", "moro-laboratory.4130.entries:2026-10-10"),
        (UsageQuotaFamily.GothicParty, "entries", "gothic-party.3706.entries:2026-10-10"),
        (UsageQuotaFamily.LostLand, "entries", "lost-land.4000.entries:2026-10-10"),
        (UsageQuotaFamily.LostLand, "bonus", "lost-land.4000.bonus:2026-10-10"),
        (UsageQuotaFamily.HerasDungeon, "entries", "heras.3900.entries:2026-10-10"),
        (UsageQuotaFamily.HerasDungeon, "bonus", "heras.3900.bonus:2026-10-10"),
        (UsageQuotaFamily.AltarDungeon, "11006", "altar.11006:2026-10-10"),
        (UsageQuotaFamily.AltarDungeon, "11007", "altar.11007:2026-10-10"),
        (UsageQuotaFamily.DespairTower, "entries", "despair.entries:2026-10-10"),
        (UsageQuotaFamily.DespairTower, "clears", "despair.clears:2026-10-10"),
        (UsageQuotaFamily.DimensionDungeon, "entries", "dimension.entries:2026-10-10"),
        (UsageQuotaFamily.DimensionDungeon, "bonus", "dimension.bonus:2026-10-10"),
    ];

    public static TheoryData<UsageQuotaFamily, string, string> CharacterCounters
    {
        get
        {
            var data = new TheoryData<UsageQuotaFamily, string, string>();
            foreach (var (family, name, stored) in StoredCounters) data.Add(family, name, stored);
            return data;
        }
    }

    /// <summary>Every such counter but Battleship's: its clears are permanent, so its keys may omit the day.</summary>
    public static TheoryData<UsageQuotaFamily, string> DatedCounters
    {
        get
        {
            var data = new TheoryData<UsageQuotaFamily, string>();
            foreach (var (family, name, _) in StoredCounters)
                if (family != UsageQuotaFamily.BattleshipGracia) data.Add(family, name);
            return data;
        }
    }

    /// <summary>Families whose rows have their own table, key, period or timestamp form.</summary>
    private static readonly UsageQuotaFamily[] OwnStorageForm =
    [
        UsageQuotaFamily.Consumable, UsageQuotaFamily.Premium, UsageQuotaFamily.MirrorDungeon,
        UsageQuotaFamily.GiantDragonCrystalExchange, UsageQuotaFamily.EpicRoad,
    ];

    [Fact]
    [Trait("Category", "Unit")]
    public void Every_family_has_a_recorded_storage_form_and_no_two_counters_share_a_stored_key()
    {
        Assert.Equal(Enum.GetValues<UsageQuotaFamily>().Order(),
            StoredCounters.Select(row => row.Family).Distinct().Concat(OwnStorageForm).Order());
        Assert.Equal(StoredCounters.Length, StoredCounters.Select(row => row.Stored).Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(CharacterCounters))]
    public async Task A_stored_counter_keeps_its_key_period_and_conditional_update(UsageQuotaFamily family, string name, string stored)
    {
        await TestGameplay.RunAsync(async () =>
        {
            await using var f = new LearningFixture();
            await f.SeedAsync();
            f.Sql($"INSERT INTO character_daily_counters(character_id,counter_key,period,value) VALUES(71,'{stored}','2026-10-10',1)");
            var store = f.Services.GetRequiredService<IUsageQuotaStore>();
            var key = new UsageQuotaKey(family, name, Day);
            Assert.Equal(new(1, null), await store.ReadAsync(Character, key, default));
            Assert.Null(await store.ReadAsync(Character, key with { Day = Day.AddDays(1) }, default));
            Assert.Null(await store.ReadAsync(new(72), key, default));

            await using (var tx = f.Scope.Begin())
            {
                Assert.False(await store.CompareExchangeAsync(new(Character, key, null, new(2, null)), default));
                Assert.False(await store.CompareExchangeAsync(new(Character, key, new(3, null), new(2, null)), default));
                Assert.True(await store.CompareExchangeAsync(new(Character, key, new(1, null), new(2, null)), default));
                var tomorrow = key with { Day = Day.AddDays(1) };
                Assert.False(await store.CompareExchangeAsync(new(Character, tomorrow, new(1, null), new(2, null)), default));
                Assert.True(await store.CompareExchangeAsync(new(Character, tomorrow, null, new(5, null)), default));
                await tx.CommitAsync(default);
            }

            Assert.Equal(new(2, null), await store.ReadAsync(Character, key, default));
            Assert.Equal(1, Rows(f, stored, "period='2026-10-10' AND value=2"));
            Assert.Equal(1, Rows(f, stored.Replace("2026-10-10", "2026-10-11"), "period='2026-10-11' AND value=5"));
            Assert.Equal(2, f.Scalar("SELECT COUNT(*) FROM character_daily_counters WHERE last_consumed_at IS NULL"));
            Assert.Equal(2, f.Scalar("SELECT COUNT(*) FROM character_daily_counters"));
        });
    }

    [Fact]
    public async Task A_battleship_clear_has_neither_a_date_in_its_key_nor_a_period()
    {
        await TestGameplay.RunAsync(async () =>
        {
            await using var f = new LearningFixture();
            await f.SeedAsync();
            var store = f.Services.GetRequiredService<IUsageQuotaStore>();
            var key = UsageQuotaKey.BattleshipGraciaClear(4109);
            await using (var tx = f.Scope.Begin())
            {
                Assert.True(await store.CompareExchangeAsync(new(Character, key, null, new(1, null)), default));
                Assert.False(await store.CompareExchangeAsync(new(Character, key, null, new(1, null)), default));
                await tx.CommitAsync(default);
            }
            Assert.Equal(1, Rows(f, "battleship-gracia.clear.4109", "period IS NULL AND value=1"));
            Assert.Equal(new(1, null), await store.ReadAsync(Character, key, default));
        });
    }

    [Fact]
    public async Task A_revive_coin_claim_under_the_undated_key_counts_for_its_own_day_only()
    {
        await TestGameplay.RunAsync(async () =>
        {
            await using var f = new LearningFixture();
            await f.SeedAsync();
            f.Sql("INSERT INTO character_daily_counters(character_id,counter_key,period,value) VALUES(71,'revive_coin_daily_claim','2026-10-10',1)");
            var store = f.Services.GetRequiredService<IUsageQuotaStore>();
            Assert.Equal(new(1, null), await store.ReadAsync(Character, UsageQuotaKey.ReviveCoin(Day), default));
            Assert.Null(await store.ReadAsync(Character, UsageQuotaKey.ReviveCoin(Day.AddDays(1)), default));
            f.Sql("UPDATE character_daily_counters SET value=0");
            Assert.Null(await store.ReadAsync(Character, UsageQuotaKey.ReviveCoin(Day), default));
        });
    }

    [Theory]
    [InlineData("entries")]
    [InlineData("bonus")]
    public async Task An_epic_road_counter_belongs_to_the_account_and_keeps_one_row_per_day(string name)
    {
        await TestGameplay.RunAsync(async () =>
        {
            await using var f = new LearningFixture();
            await f.SeedAsync();
            var stored = "epic-road.6004." + name;
            f.Sql($"INSERT INTO account_daily_counters(account_id,counter_key,period,value) VALUES(1,'{stored}',{Day.DayNumber},1)");
            var store = f.Services.GetRequiredService<IUsageQuotaStore>();
            var key = UsageQuotaKey.EpicRoad(name, Day);
            var tomorrow = UsageQuotaKey.EpicRoad(name, Day.AddDays(1));
            Assert.Equal(new(1, null), await store.ReadAccountAsync(new(1), key, default));
            Assert.Null(await store.ReadAccountAsync(new(2), key, default));
            Assert.Null(await store.ReadAccountAsync(new(1), tomorrow, default));
            await using (var tx = f.Scope.Begin())
            {
                Assert.False(await store.CompareExchangeAsync(new(default, key, null, new(2, null), new(1)), default));
                Assert.True(await store.CompareExchangeAsync(new(default, key, new(1, null), new(2, null), new(1)), default));
                Assert.True(await store.CompareExchangeAsync(new(default, tomorrow, null, new(1, null), new(1)), default));
                await tx.CommitAsync(default);
            }
            Assert.Equal(2, f.Scalar($"SELECT value FROM account_daily_counters WHERE counter_key='{stored}' AND period={Day.DayNumber}"));
            Assert.Equal(1, f.Scalar($"SELECT value FROM account_daily_counters WHERE counter_key='{stored}' AND period={Day.DayNumber + 1}"));
            Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM character_daily_counters"));
            // An account counter is not a character's, nor the other way round.
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ReadAsync(Character, key, default).AsTask());
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                store.ReadAccountAsync(new(1), UsageQuotaKey.LostLand(Day), default).AsTask());
        });
    }

    [Theory]
    [InlineData(UsageQuotaFamily.ReviveCoin, "entries")]
    [InlineData(UsageQuotaFamily.AncientGate, "entries")]
    [InlineData(UsageQuotaFamily.DailyBossTower, "entries")]
    [InlineData(UsageQuotaFamily.TreasureCity, "bonus")]
    [InlineData(UsageQuotaFamily.TreasureCity, "Entries")]
    [InlineData(UsageQuotaFamily.GoldSilverHorn, "bonus")]
    [InlineData(UsageQuotaFamily.TournamentDungeon, "entries")]
    [InlineData(UsageQuotaFamily.MoroLaboratory, "bonus")]
    [InlineData(UsageQuotaFamily.GothicParty, "bonus")]
    [InlineData(UsageQuotaFamily.LostLand, "clears")]
    [InlineData(UsageQuotaFamily.HerasDungeon, "clears")]
    [InlineData(UsageQuotaFamily.AltarDungeon, "entries")]
    [InlineData(UsageQuotaFamily.DespairTower, "bonus")]
    [InlineData(UsageQuotaFamily.DimensionDungeon, "clears")]
    [InlineData(UsageQuotaFamily.MirrorDungeon, "bonus")]
    public async Task The_store_refuses_a_counter_its_family_does_not_have(UsageQuotaFamily family, string name) =>
        await AssertStoreRefusesAsync(new(family, name, Day));

    [Theory]
    [MemberData(nameof(DatedCounters))]
    public async Task The_store_refuses_a_daily_counter_without_its_day(UsageQuotaFamily family, string name) =>
        await AssertStoreRefusesAsync(new(family, name));

    [Fact]
    public async Task An_unknown_epic_road_counter_is_refused()
    {
        await TestGameplay.RunAsync(async () =>
        {
            await using var f = new LearningFixture();
            await f.SeedAsync();
            var store = f.Services.GetRequiredService<IUsageQuotaStore>();
            var key = UsageQuotaKey.EpicRoad("clears", Day);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAccountAsync(new(1), key, default).AsTask());
            await using var tx = f.Scope.Begin();
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                store.CompareExchangeAsync(new(default, key, null, new(1, null), new(1)), default).AsTask());
        });
    }

    /// <summary>One real fact per way a family settles, and whether settling it announces a refresh.</summary>
    public static TheoryData<string, bool> Settlements => new()
    {
        { "consumable", true }, { "premium", true }, { "mirror", true }, { "dimension", true }, { "dimension-bonus", true },
        { "despair", true }, { "altar", true }, { "tournament", true }, { "heras", true }, { "gold-silver-horn", true },
        { "revive-coin", true }, { "giant-dragon", true }, { "lost-land", true }, { "lost-land-ticket", true },
        { "moro", true }, { "round-table", true }, { "round-table-clear", true }, { "battleship", true },
        { "three-kingdoms", true }, { "three-kingdoms-clear", true }, { "gothic", true }, { "anton-clear", true },
        { "anton-drop", false }, { "anton-reward", false }, { "ancient-gate", false }, { "daily-boss-tower", false },
        { "treasure-city", false }, { "epic-road", false },
    };

    [Theory]
    [MemberData(nameof(Settlements))]
    public async Task Settling_a_fact_announces_a_refresh_only_where_the_family_has_one_and_refuses_a_replay(string fact, bool refreshes)
    {
        await TestGameplay.RunAsync(async () =>
        {
            await using var f = new LearningFixture();
            await f.SeedAsync();
            var events = f.Services.GetRequiredService<IEventService>();
            await using (var tx = f.Scope.Begin())
            {
                await SettleAsync(events, fact);
                await tx.CommitAsync(default);
            }
            Assert.Equal(refreshes ? 1 : 0, f.Scalar("SELECT COUNT(*) FROM domain_events WHERE event_type='usage-quota.changed'"));
            var counters = Counters(f);
            Assert.Equal(1, counters);

            await using (var tx = f.Scope.Begin())
                await Assert.ThrowsAsync<InvalidOperationException>(() => SettleAsync(events, fact));
            Assert.Equal(counters, Counters(f));
            Assert.Equal(refreshes ? 1 : 0, f.Scalar("SELECT COUNT(*) FROM domain_events"));
        });

        static long Counters(LearningFixture f) => f.Scalar("SELECT (SELECT COUNT(*) FROM character_daily_counters)"
            + " + (SELECT COUNT(*) FROM account_daily_counters) + (SELECT COUNT(*) FROM character_mirror_daily)");
    }

    private static Task SettleAsync(IEventService events, string fact) => (fact switch
    {
        "consumable" => events.DirectAsync(new ConsumableUsageRecorded(Character, 3330, null, new(1, At))),
        "premium" => events.DirectAsync(new PremiumUsageRecorded(Character, [new("premium_free_gold_card_used", null, 1, At)])),
        "mirror" => events.DirectAsync(new MirrorEntryRecorded([new(new(1), Character, Day, 0, 1)])),
        "dimension" => events.DirectAsync(new DimensionEntryRecorded([new(Character, Day, null, 1)])),
        "dimension-bonus" => events.DirectAsync(new DimensionBonusRecorded(Character, Day, null, 1)),
        "despair" => events.DirectAsync(new DespairQuotaRecorded(Character, Day, "clears", null, 1)),
        "altar" => events.DirectAsync(new AltarEntryRecorded(Character, 11006, Day, null, 1)),
        "tournament" => events.DirectAsync(new TournamentEntryRecorded(Character, 120, Day, null, 1)),
        "heras" => events.DirectAsync(new HerasQuotaRecorded(Character, Day, "bonus", null, 1)),
        "gold-silver-horn" => events.DirectAsync(new GoldSilverHornEntryRecorded(Character, Day, null, 1)),
        "revive-coin" => events.DirectAsync(new ReviveCoinClaimRecorded(Character, Day, null)),
        "giant-dragon" => events.DirectAsync(new GiantDragonCrystalExchangeRecorded(Character, At, null)),
        "lost-land" => events.DirectAsync(new LostLandEntryRecorded(Character, Day, null, 1)),
        "lost-land-ticket" => events.DirectAsync(new LostLandTicketUsed(Character, Day, null)),
        "moro" => events.DirectAsync(new MoroLaboratoryEntryRecorded(Character, Day, null, 1)),
        "round-table" => events.DirectAsync(new RoundTableEntryRecorded(Character, 4125, Day, null, 1)),
        "round-table-clear" => events.DirectAsync(new RoundTableStageCleared(Character, 4125, Day)),
        "battleship" => events.DirectAsync(new BattleshipGraciaQuotaRecorded([new(Character, UsageQuotaKey.BattleshipGraciaClear(4108), null, new(1, null))])),
        "three-kingdoms" => events.DirectAsync(new ThreeKingdomsEntryRecorded(Character, UsageQuotaKey.ThreeKingdoms(4115, Day), null, 1)),
        "three-kingdoms-clear" => events.DirectAsync(new ThreeKingdomsStageCleared(Character, 4115, Day)),
        "gothic" => events.DirectAsync(new GothicPartyEntryRecorded(Character, Day, null, 1)),
        "anton-clear" => events.DirectAsync(new AntonConquestStageCleared(Character, 1, 245, Day)),
        "anton-drop" => events.DirectAsync(new AntonConquestMonsterDropRecorded(1, 900, Day, [Character])),
        "anton-reward" => events.DirectAsync(new AntonConquestRewardClaimed(Character, 1, 247, Day)),
        "ancient-gate" => events.DirectAsync(new AncientGateEquipmentAttemptRecorded(Day, [Character])),
        "daily-boss-tower" => events.DirectAsync(new DailyBossTowerProgressRecorded(Character, Day, "page-clears", null, 1)),
        "treasure-city" => events.DirectAsync(new TreasureCityQuotaRecorded(Character, UsageQuotaKey.TreasureCity("recommended-clears", Day), null, 1)),
        "epic-road" => events.DirectAsync(new EpicRoadQuotaRecorded(new(1), Day, "entries", null, 1)),
        _ => throw new ArgumentOutOfRangeException(nameof(fact), fact, null),
    }).AsTask();

    [Fact]
    public async Task Facts_naming_a_counter_or_value_their_family_does_not_have_change_nothing()
    {
        await TestGameplay.RunAsync(async () =>
        {
            await using var f = new LearningFixture();
            await f.SeedAsync();
            var events = f.Services.GetRequiredService<IEventService>();
            Func<Task>[] refused =
            [
                () => events.DirectAsync(new DespairQuotaRecorded(Character, Day, "bonus", null, 1)).AsTask(),
                () => events.DirectAsync(new HerasQuotaRecorded(Character, Day, "clears", null, 1)).AsTask(),
                () => events.DirectAsync(new DailyBossTowerProgressRecorded(Character, Day, "entries", null, 1)).AsTask(),
                () => events.DirectAsync(new DailyBossTowerProgressRecorded(Character, Day, "tower-clear", null, 2)).AsTask(),
                () => events.DirectAsync(new TreasureCityQuotaRecorded(Character, UsageQuotaKey.TreasureCity("bonus", Day), null, 1)).AsTask(),
                () => events.DirectAsync(new TreasureCityQuotaRecorded(Character, new(UsageQuotaFamily.TreasureCity, "entries"), null, 1)).AsTask(),
                () => events.DirectAsync(new TreasureCityQuotaRecorded(Character, UsageQuotaKey.LostLand(Day), null, 1)).AsTask(),
                () => events.DirectAsync(new EpicRoadQuotaRecorded(new(1), Day, "clears", null, 1)).AsTask(),
                () => events.DirectAsync(new EpicRoadQuotaRecorded(new(1), Day, "entries", null, 256)).AsTask(),
                () => events.DirectAsync(new RoundTableEntryRecorded(Character, 4125, Day, null, 2)).AsTask(),
                () => events.DirectAsync(new ThreeKingdomsStageCleared(Character, 4119, Day)).AsTask(),
                () => events.DirectAsync(new LostLandEntryRecorded(Character, Day, null, -1)).AsTask(),
            ];
            await using (var tx = f.Scope.Begin())
            {
                foreach (var settle in refused) await Assert.ThrowsAsync<InvalidDataException>(settle);
                await tx.CommitAsync(default);
            }
            Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM character_daily_counters"));
            Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM account_daily_counters"));
            Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM domain_events"));
        });
    }

    /// <summary>A family fills its own part of the snapshot and no other; one without a client view fills none.</summary>
    [Theory]
    [InlineData(UsageQuotaFamily.Consumable)]
    [InlineData(UsageQuotaFamily.Premium, nameof(UsageQuotaSnapshot.Entitlements), nameof(UsageQuotaSnapshot.PremiumUsage))]
    [InlineData(UsageQuotaFamily.MirrorDungeon, nameof(UsageQuotaSnapshot.Mirror))]
    [InlineData(UsageQuotaFamily.DimensionDungeon, nameof(UsageQuotaSnapshot.Dimension))]
    [InlineData(UsageQuotaFamily.HerasDungeon, nameof(UsageQuotaSnapshot.Heras))]
    [InlineData(UsageQuotaFamily.DespairTower, nameof(UsageQuotaSnapshot.Despair))]
    [InlineData(UsageQuotaFamily.AltarDungeon, nameof(UsageQuotaSnapshot.Altars))]
    [InlineData(UsageQuotaFamily.TournamentDungeon, nameof(UsageQuotaSnapshot.Tournaments))]
    [InlineData(UsageQuotaFamily.GoldSilverHorn, nameof(UsageQuotaSnapshot.GoldSilverHorn))]
    [InlineData(UsageQuotaFamily.LostLand, nameof(UsageQuotaSnapshot.LostLand))]
    [InlineData(UsageQuotaFamily.ReviveCoin, nameof(UsageQuotaSnapshot.ReviveCoinClaimed))]
    [InlineData(UsageQuotaFamily.MoroLaboratory, nameof(UsageQuotaSnapshot.MoroLaboratoryRemaining))]
    [InlineData(UsageQuotaFamily.RoundTable, nameof(UsageQuotaSnapshot.RoundTable))]
    [InlineData(UsageQuotaFamily.ThreeKingdoms, nameof(UsageQuotaSnapshot.ThreeKingdoms), nameof(UsageQuotaSnapshot.ThreeKingdomsProgress))]
    [InlineData(UsageQuotaFamily.GothicParty, nameof(UsageQuotaSnapshot.GothicParty))]
    [InlineData(UsageQuotaFamily.EpicRoad, nameof(UsageQuotaSnapshot.EpicRoadRemaining))]
    [InlineData(UsageQuotaFamily.BattleshipGracia, nameof(UsageQuotaSnapshot.BattleshipGracia))]
    [InlineData(UsageQuotaFamily.AntonConquest, nameof(UsageQuotaSnapshot.AntonConquest))]
    [InlineData(UsageQuotaFamily.GiantDragonCrystalExchange)]
    [InlineData(UsageQuotaFamily.AncientGate)]
    [InlineData(UsageQuotaFamily.DailyBossTower)]
    [InlineData(UsageQuotaFamily.TreasureCity)]
    public async Task A_family_fills_only_its_own_part_of_the_snapshot(UsageQuotaFamily family, params string[] parts)
    {
        await using var f = new LearningFixture(configure: AddOpenAllowances);
        await f.SeedAsync();
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            var snapshot = await f.Services.GetRequiredService<IUsageQuotaSnapshotDomainService>()
                .ReadAsync(new(1), Character, family, default);
            var filled = typeof(UsageQuotaSnapshot).GetProperties()
                .Where(part => part.Name != nameof(UsageQuotaSnapshot.At))
                .Where(part => part.GetValue(snapshot) switch
                {
                    null => false,
                    // The snapshot's list parts are empty rather than null for the other families.
                    System.Collections.ICollection list => list.Count > 0,
                    _ => true,
                })
                .Select(part => part.Name);
            Assert.Equal(parts.Order(), filled.Order());
        });
    }

    // Each allowance is answered by a stand-in: some need the archive, and others open only on certain days.
    private static void AddOpenAllowances(IServiceCollection services)
    {
        services.AddSingleton(Answering<IDespairTowerDomainService>(new DespairTowerStatus(1, 1, [])));
        services.AddSingleton(Answering<IAltarDungeonDomainService>(One(new AltarQuotaSnapshot(11006, Day, 0, 1, 1))));
        services.AddSingleton(Answering<ITournamentDungeonDomainService>(One(new TournamentQuotaSnapshot(120, Day, 0, 1, 1))));
        services.AddSingleton(Answering<IGoldSilverHornDomainService>(new GoldSilverHornQuotaSnapshot(4123, Day, 0, 3)));
        services.AddSingleton(Answering<ILostLandDungeonDomainService>(new LostLandQuotaSnapshot(Day, 1, 0, 0)));
        services.AddSingleton(Answering<IRoundTableDungeonDomainService>(new RoundTableDungeonState([], 0, 0)));
        services.AddSingleton(Answering<IThreeKingdomsDungeonDomainService>(
            One(new ThreeKingdomsRemainingEntries(4115, 1)), new ThreeKingdomsProgress(0, 0)));
        services.AddSingleton(Answering<IGothicPartyDungeonDomainService>(new GothicPartyQuotaSnapshot(3706, 1)));
        services.AddSingleton(Answering<IEpicRoadAccessDomainService>((byte)1));
        services.AddSingleton(Answering<IBattleshipGraciaDomainService>(One((4108, 1))));
        services.AddSingleton(Answering<IAntonConquestDomainService>(One(new AntonConquestSyncState(28, 0, 0, []))));

        static List<T> One<T>(T element) => [element];
    }

    /// <summary>A service whose reads return whichever answer fits their result type.</summary>
    private static T Answering<T>(params object[] answers) where T : class => TestRequired.Absent<T>((method, _) =>
        method.ReturnType is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(ValueTask<>)
            && answers.FirstOrDefault(type.GenericTypeArguments[0].IsInstanceOfType) is { } answer
            ? Activator.CreateInstance(type, answer) : null);

    private static async Task AssertStoreRefusesAsync(UsageQuotaKey key) => await TestGameplay.RunAsync(async () =>
    {
        await using var f = new LearningFixture();
        await f.SeedAsync();
        var store = f.Services.GetRequiredService<IUsageQuotaStore>();
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(Character, key, default).AsTask());
        await using (var tx = f.Scope.Begin())
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                store.CompareExchangeAsync(new(Character, key, null, new(1, null), new(1)), default).AsTask());
            await tx.CommitAsync(default);
        }
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM character_daily_counters"));
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM character_mirror_daily"));
    });

    private static long Rows(LearningFixture f, string stored, string condition) =>
        f.Scalar($"SELECT COUNT(*) FROM character_daily_counters WHERE character_id=71 AND counter_key='{stored}' AND {condition}");
}
