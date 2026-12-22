using System.Globalization;
using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Quests;

internal sealed class OrdinaryDailyQuestDomainService(
    ICharacterDailyCounterTable counters, IDailyResetRuleService reset, TimeProvider clock, QuestRuleParticipants rules)
{
    private const string KeyPrefix = "quest.daily-completion:";

    internal bool AppliesTo(QuestDefinition quest) =>
        quest.Grade == QuestGrade.Daily && !QuestAvailabilityRuleService.IsManagedDaily(quest)
        && quest.QuestId is not (ISouthernDaleQuestDomainService.QuestId or IGiantDragonCrystalExchangeDomainService.QuestId)
        && rules.Find(quest.QuestId) is null;

    internal async ValueTask<IReadOnlySet<int>> ReadCompletedAsync(CharacterId character, CancellationToken ct)
    {
        var keys = await counters.ReadClaimedKeysAsync(character, KeyPrefix, CurrentPeriod(), ct).ConfigureAwait(false);
        var completed = new HashSet<int>();
        foreach (var key in keys)
            if (int.TryParse(key.AsSpan(KeyPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var quest))
                completed.Add(quest);
        return completed;
    }

    internal async ValueTask<bool> HasCompletedAsync(CharacterId character, int quest, CancellationToken ct)
    {
        var period = CurrentPeriod();
        var claimed = await counters.FindClaimedPeriodAsync(character, Key(quest), ct).ConfigureAwait(false);
        return string.CompareOrdinal(claimed, period) >= 0;
    }

    internal ValueTask<bool> TryRecordCompletionAsync(CharacterId character, int quest, CancellationToken ct) =>
        counters.TryClaimOnceAsync(character, Key(quest), CurrentPeriod(), ct);

    private string CurrentPeriod() => reset.PeriodDay(clock.GetUtcNow()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Key(int quest) => KeyPrefix + quest.ToString(CultureInfo.InvariantCulture);
}
