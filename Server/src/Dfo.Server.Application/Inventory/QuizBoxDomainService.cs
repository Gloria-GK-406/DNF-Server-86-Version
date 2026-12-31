using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class QuizBoxDomainService(ICharacterBusinessInventoryDomainService bags,
    IOpeningInventoryDomainService inventory, IPackageOpeningRuleService rules, IOpeningEffectPlanRuleService plans,
    ICharacterDomainService characters, TimeProvider clock) : IQuizBoxDomainService
{
    private sealed record Pending(SelectedSessionIdentity Session, BusinessSlot Slot, int Item, int Expected, DateTimeOffset Until);
    private readonly Dictionary<CharacterId, Pending> pending = [];

    public async ValueTask<int?> OpenAsync(SelectedSessionIdentity session, BusinessSlot slot, int item, CancellationToken ct)
    {
        GameplayWriteAssertion.Writing(nameof(QuizBoxDomainService) + "." + nameof(OpenAsync));
        try
        {
            var box = await rules.DefinitionAsync(item, OpeningPackageKind.Quiz, ct).ConfigureAwait(false);
            if (box.QuizPools is null) return null;
        }
        catch (OpeningRejectedException) { return null; }
        var bag = bags.GetStore(session.CharacterId, BusinessInventoryStoreKind.Item).FindContainer(slot.Space);
        if (bag is null) return null;
        var source = await bag.GetAsync(slot.Index, ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (source is null || !source.IsPile || source.Count <= 0 || source.ItemId != item
            || source.Snapshot.Lifetime.IsExpired(now)) return null;
        var value = Random.Shared.Next(1, int.MaxValue);
        // A21 reports a local verdict. Character 2 matched both observed successful submissions.
        foreach (var key in pending.Where(x => x.Value.Until <= now).Select(x => x.Key).ToArray())
            pending.Remove(key);
        pending[session.CharacterId] = new(session, slot, item, value ^ session.CharacterId.Value, now.AddMinutes(5));
        return value;
    }

    public async ValueTask<QuizSettlement> AnswerAsync(SelectedSessionIdentity session, BusinessSlot slot,
        int item, int answer, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        GameplayWriteAssertion.Writing(nameof(QuizBoxDomainService) + "." + nameof(AnswerAsync));
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var now = clock.GetUtcNow();
        if (!pending.TryGetValue(session.CharacterId, out var quiz) || quiz.Session != session
            || quiz.Item != item || quiz.Slot != slot || now >= quiz.Until
            || (answer != -1 && answer != quiz.Expected))
            throw new OpeningRejectedException(OpeningRejection.InvalidRequest, "Quiz submission mismatch.");
        // One attempt per opening, including failures. Reopen the retained box to retry.
        pending.Remove(session.CharacterId);
        var source = await inventory.SourceAsync(session, slot, now, ct).ConfigureAwait(false);
        if (source.ItemId != item) throw new OpeningRejectedException(OpeningRejection.WrongItem, "Quiz source changed.");
        var box = await rules.DefinitionAsync(item, OpeningPackageKind.Quiz, ct).ConfigureAwait(false);
        var pools = box.QuizPools ?? throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Missing quiz pools.");
        var pool = answer == -1 ? pools.Incorrect : pools.Correct;
        var definition = await rules.DefinitionAsync(pool, OpeningPackageKind.Package, ct).ConfigureAwait(false);
        if (definition.Kind != OpeningPackageKind.Package || definition.MaterialCount != 0 || definition.GoldCost != 0
            || definition.Pools is not [{ Draws: 1 }] || !definition.FixedRewards.IsEmpty)
            throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Invalid quiz reward pool.");
        var useRule = await plans.SourceRuleAsync(item, ct).ConfigureAwait(false);
        await inventory.RequireRoomAsync(session, rules.RoomBeforeDrawing(definition), ct).ConfigureAwait(false);
        var job = await OpenerJob.ReadAsync(characters, session, ct).ConfigureAwait(false);
        var drawn = rules.Roll(definition, new([], default, job), Random.Shared.Next());
        if (drawn.Length != 1) throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Expected one quiz reward.");
        var rolled = await rules.ExpandAsync(drawn, job, Random.Shared.Next(), ct).ConfigureAwait(false);
        var grants = await rules.PrepareAsync(rolled, now, ct).ConfigureAwait(false);
        if (grants.IsEmpty) throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Empty quiz reward.");
        var plan = plans.Build(item, useRule, plans.SourceCosts(slot, item, useRule, 1), grants,
            await inventory.ReadPremiumsAsync(session, ct).ConfigureAwait(false), now);
        var receipt = (await inventory.ApplyAsync(session, plan, now, footprint, ct).ConfigureAwait(false)).Inventory;
        return new(receipt, answer != -1, pool);
    }
}
