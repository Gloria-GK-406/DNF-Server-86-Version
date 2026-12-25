using System.Globalization;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Accounts;

namespace Dfo.Server.Persistence.Accounts;

/// <summary>Preserves the existing tables, counter keys, timestamps, and mirror per-game-day buckets.</summary>
internal sealed class LegacyUsageQuotaStore(IConsumableUsageTable consumables,
    IPremiumServiceUsageTable premiums, IMirrorAradQuestDomainStore mirror, SqliteDatabase database) : IUsageQuotaStore
{
    public async ValueTask<UsageQuotaValue?> ReadAccountAsync(AccountId account, UsageQuotaKey key, CancellationToken ct) =>
        (await database.ReadAllAsync("""
                SELECT value FROM account_daily_counters WHERE account_id=@id AND counter_key=@key AND period=@period
                """, p => { p.AddWithValue("@id", account.Value); p.AddWithValue("@key", AccountKey(key));
                    p.AddWithValue("@period", Day(key).DayNumber); },
            r => new UsageQuotaValue(r.GetInt32(0), null), ct).ConfigureAwait(false)).SingleOrDefault();

    public async ValueTask<UsageQuotaValue?> ReadAsync(CharacterId character, UsageQuotaKey key, CancellationToken ct)
    {
        if (CounterKey(key) is { } counter) return await ReadCounterAsync(character, key, counter, ct).ConfigureAwait(false);
        switch (key.Family)
        {
            case UsageQuotaFamily.GiantDragonCrystalExchange:
                return (await database.ReadAllAsync("""
                    SELECT value FROM character_daily_counters WHERE character_id=@id
                    AND counter_key='giant-dragon.quest.8557' AND period=@period
                    """, p => { p.AddWithValue("@id", character.Value); p.AddWithValue("@period", key.Name); },
                    r => new UsageQuotaValue(r.GetInt32(0), null), ct).ConfigureAwait(false)).SingleOrDefault();
            case UsageQuotaFamily.Consumable:
                var item = await consumables.ReadAsync(character, ItemId(key), ct).ConfigureAwait(false);
                return item is null ? null : new(item.UsedCount, item.LastUsedAt);
            case UsageQuotaFamily.Premium:
                var premium = await premiums.ReadAsync(character, key.Name, ct).ConfigureAwait(false);
                return premium is null ? null : new(premium.UsedCount, premium.LastConsumedAt);
            case UsageQuotaFamily.MirrorDungeon:
                var row = await mirror.ReadQuotaAsync(character, Day(key), ct).ConfigureAwait(false);
                return new(MirrorValue(row, key.Name), null);
            default: throw new ArgumentOutOfRangeException(nameof(key));
        }
    }

    private async ValueTask<UsageQuotaValue?> ReadCounterAsync(CharacterId character, UsageQuotaKey key, string counter, CancellationToken ct)
    {
        // Legacy claims used one key with an explicit period; retain only that day's claim.
        if (key.Family == UsageQuotaFamily.ReviveCoin)
            return (await database.ReadAllAsync("""
                SELECT value FROM character_daily_counters WHERE character_id=@id
                AND (counter_key=@key OR (counter_key='revive_coin_daily_claim' AND period=@period AND value>0))
                ORDER BY value DESC LIMIT 1
                """, p => { p.AddWithValue("@id", character.Value); p.AddWithValue("@key", counter);
                    p.AddWithValue("@period", DayText(key)); },
                r => new UsageQuotaValue(r.GetInt32(0), null), ct).ConfigureAwait(false)).SingleOrDefault();
        return (await database.ReadAllAsync("SELECT value FROM character_daily_counters WHERE character_id=@id AND counter_key=@key",
            SqliteOwner.Character(character.Value).With(counter),
            p => { p.AddWithValue("@id", character.Value); p.AddWithValue("@key", counter); },
            r => new UsageQuotaValue(r.GetInt32(0), null), ct).ConfigureAwait(false)).SingleOrDefault();
    }

    public async ValueTask<IReadOnlyDictionary<int, UsageQuotaValue>> ReadConsumablesAsync(CharacterId character, CancellationToken ct) =>
        (await consumables.ReadAllAsync(character, ct).ConfigureAwait(false))
            .ToDictionary(x => x.Key, x => new UsageQuotaValue(x.Value.UsedCount, x.Value.LastUsedAt));

    public ValueTask<MirrorDailyQuota> ReadMirrorAsync(CharacterId character, DateOnly day, CancellationToken ct) =>
        mirror.ReadQuotaAsync(character, day, ct);

    public async ValueTask<bool> CompareExchangeAsync(UsageQuotaWrite write, CancellationToken ct)
    {
        var (character, key, expected, value, owner) = write;
        if (CounterKey(key) is { } counter)
            return await database.ExecuteAsync("""
                INSERT INTO character_daily_counters(character_id,counter_key,period,value,last_consumed_at)
                SELECT @id,@key,@period,@value,NULL
                WHERE @exists=0 OR EXISTS(SELECT 1 FROM character_daily_counters
                    WHERE character_id=@id AND counter_key=@key AND value=@old)
                ON CONFLICT(character_id,counter_key) DO UPDATE SET value=excluded.value
                WHERE @exists=1 AND value=@old
                """, p => { p.AddWithValue("@id", character.Value); p.AddWithValue("@key", counter);
                    p.AddWithValue("@period", IsUndated(key) ? DBNull.Value : DayText(key));
                    p.AddWithValue("@value", value.UsedCount); p.AddWithValue("@exists", expected is null ? 0 : 1);
                    p.AddWithValue("@old", expected?.UsedCount ?? 0); }, ct).ConfigureAwait(false) == 1;
        switch (key.Family)
        {
            case UsageQuotaFamily.EpicRoad:
                return await database.ExecuteAsync("""
                    INSERT INTO account_daily_counters(account_id,counter_key,period,value)
                    SELECT @id,@key,@period,@value
                    WHERE @exists=0 OR EXISTS(SELECT 1 FROM account_daily_counters
                        WHERE account_id=@id AND counter_key=@key AND period=@period AND value=@old)
                    ON CONFLICT(account_id,counter_key,period) DO UPDATE SET value=excluded.value
                    WHERE @exists=1 AND value=@old
                    """, p =>
                {
                    p.AddWithValue("@id", (owner ?? throw new InvalidOperationException("Account quota requires an owner.")).Value);
                    p.AddWithValue("@key", AccountKey(key));
                    p.AddWithValue("@period", Day(key).DayNumber);
                    p.AddWithValue("@value", value.UsedCount);
                    p.AddWithValue("@exists", expected is null ? 0 : 1);
                    p.AddWithValue("@old", expected?.UsedCount ?? 0);
                }, ct).ConfigureAwait(false) == 1;
            case UsageQuotaFamily.GiantDragonCrystalExchange:
                // Retain the fixed legacy key and its Unix-period field. A stale null claim
                // may replace an older period, but cannot overwrite this period's winning claim.
                return await database.ExecuteAsync("""
                    INSERT INTO character_daily_counters(character_id,counter_key,period,value,last_consumed_at)
                    SELECT @id,'giant-dragon.quest.8557',@period,@value,NULL
                    WHERE @exists=0 OR EXISTS(SELECT 1 FROM character_daily_counters
                        WHERE character_id=@id AND counter_key='giant-dragon.quest.8557'
                        AND period=@period AND value=@old)
                    ON CONFLICT(character_id,counter_key) DO UPDATE SET period=excluded.period,value=excluded.value,last_consumed_at=NULL
                    WHERE (@exists=0 AND (period IS NULL OR period<>@period)) OR (@exists=1 AND period=@period AND value=@old)
                    """, p => { p.AddWithValue("@id", character.Value); p.AddWithValue("@period", key.Name);
                        p.AddWithValue("@value", value.UsedCount); p.AddWithValue("@exists", expected is null ? 0 : 1);
                        p.AddWithValue("@old", expected?.UsedCount ?? 0); }, ct).ConfigureAwait(false) == 1;
            case UsageQuotaFamily.Consumable:
                return await consumables.TryWriteAsync(character, ItemId(key), expected.Consumable(),
                    value.UsedCount, value.LastUsedAt!.Value, ct).ConfigureAwait(false) == 1;
            case UsageQuotaFamily.Premium:
                return await premiums.TryWriteAsync(character, key.Name, expected.Premium(),
                    value.UsedCount, value.LastUsedAt!.Value, ct).ConfigureAwait(false) == 1;
            case UsageQuotaFamily.MirrorDungeon:
                // All writes are serialized by the existing business transaction admission.
                // Read-check-write joins that same SQLite transaction, preserving other fields.
                var day = Day(key);
                var current = await mirror.ReadQuotaAsync(character, day, ct).ConfigureAwait(false);
                if (expected != new UsageQuotaValue(MirrorValue(current, key.Name), null)) return false;
                var next = key.Name switch
                {
                    "entries" => current with { Entries = value.UsedCount },
                    "clears" => current with { Clears = value.UsedCount },
                    "daily-reward" when value.UsedCount is 0 or 1 => current with { DailyRewardClaimed = value.UsedCount == 1 },
                    _ => throw new InvalidDataException("Unknown mirror quota field."),
                };
                await mirror.WriteQuotaAsync(owner ?? throw new InvalidOperationException("Mirror quota requires its owner."),
                    character, day, next, ct).ConfigureAwait(false);
                return true;
            default: throw new ArgumentOutOfRangeException(nameof(write));
        }
    }
    private static string AccountKey(UsageQuotaKey key) => key.Family == UsageQuotaFamily.EpicRoad && UsageQuotaFamilies.HasCounter(key)
        ? "epic-road.6004." + key.Name : throw new InvalidDataException("Invalid account quota key.");

    /// <summary>
    /// The counter_key of a family kept one row per counter in character_daily_counters; null for a family whose rows
    /// take another form. Reading and writing both go by this answer, and the exact spelling is what existing databases hold.
    /// </summary>
    private static string? CounterKey(UsageQuotaKey key)
    {
        var counter = key.Family switch
        {
            // The claim is this family's only counter, and its key has never spelled out the name.
            UsageQuotaFamily.ReviveCoin => "revive_coin_daily_claim",
            UsageQuotaFamily.RoundTable => "round-table." + key.Name,
            UsageQuotaFamily.AncientGate => "ancient-gate." + key.Name,
            UsageQuotaFamily.BattleshipGracia => "battleship-gracia." + key.Name,
            UsageQuotaFamily.ThreeKingdoms => "three-kingdoms." + key.Name,
            UsageQuotaFamily.AntonConquest => "anton-conquest." + key.Name,
            UsageQuotaFamily.DailyBossTower => "daily-boss-tower." + key.Name,
            UsageQuotaFamily.TreasureCity => "treasure-city." + key.Name,
            UsageQuotaFamily.GoldSilverHorn => "gold-silver-horn.4123." + key.Name,
            UsageQuotaFamily.TournamentDungeon => "tournament." + key.Name,
            UsageQuotaFamily.MoroLaboratory => "moro-laboratory.4130." + key.Name,
            UsageQuotaFamily.GothicParty => "gothic-party.3706." + key.Name,
            UsageQuotaFamily.LostLand => "lost-land.4000." + key.Name,
            UsageQuotaFamily.HerasDungeon => "heras.3900." + key.Name,
            UsageQuotaFamily.AltarDungeon => "altar." + key.Name,
            UsageQuotaFamily.DespairTower => "despair." + key.Name,
            UsageQuotaFamily.DimensionDungeon => "dimension." + key.Name,
            UsageQuotaFamily.Consumable or UsageQuotaFamily.Premium or UsageQuotaFamily.MirrorDungeon
                or UsageQuotaFamily.GiantDragonCrystalExchange or UsageQuotaFamily.EpicRoad => null,
        };
        if (counter is null) return null;
        if (!UsageQuotaFamilies.HasCounter(key)) throw new InvalidDataException($"Invalid {key.Family} quota key.");
        return IsUndated(key) ? counter : counter + ":" + DayText(key);
    }

    /// <summary>A Battleship clear is permanent, so neither its key nor its period column has a day.</summary>
    private static bool IsUndated(UsageQuotaKey key) => key is { Family: UsageQuotaFamily.BattleshipGracia, Day: null };
    private static string DayText(UsageQuotaKey key) => Day(key).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static int ItemId(UsageQuotaKey key) => int.TryParse(key.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
        ? id : throw new InvalidDataException("Invalid consumable quota key.");
    private static DateOnly Day(UsageQuotaKey key) => key.Day ?? throw new InvalidDataException("Daily quota requires a day.");
    private static int MirrorValue(MirrorDailyQuota quota, string name) => name switch
    {
        "entries" => quota.Entries, "clears" => quota.Clears, "daily-reward" => quota.DailyRewardClaimed ? 1 : 0,
        _ => throw new InvalidDataException("Unknown mirror quota field."),
    };
}
