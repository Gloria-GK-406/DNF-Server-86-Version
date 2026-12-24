using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Application.World;

/// <summary>Evaluates a Lost Land conditional summon without reading or changing a live room.</summary>
internal static class LostLandRespawnPolicy
{
    internal readonly record struct Facts(DateTimeOffset Now, DateTimeOffset? LastSummonedAt,
        int Living, int SummonedInRun, int RunLimit, int UsedSequences, int Requested);

    internal readonly record struct Decision(DungeonRoomActor Template, int Count, string? Refusal)
    {
        public static Decision Reject(string reason) => new(default, 0, reason);
    }

    private readonly record struct Rule(int MaxAlive, TimeSpan Cooldown)
    {
        public static Rule? Resolve(DungeonRoomActor template)
        {
            // A21 conditional summon parameters follow the level field: unused here, maxCount, cooldownSeconds.
            if (template.Declaration?.Parameters is not [_, var maxAlive, var seconds, ..]
                || maxAlive <= 0 || seconds < 0)
                return null;
            return new(maxAlive, TimeSpan.FromSeconds(seconds));
        }
    }

    public static Decision Decide(IReadOnlyList<DungeonRoomActor> templates, Facts facts)
    {
        if (templates.Count == 0) return Decision.Reject("MapDeclaresNoSummon");
        var template = templates[0];
        if (Rule.Resolve(template) is not { } rule) return Decision.Reject("InvalidSummonDeclaration");
        if (rule.Cooldown > TimeSpan.Zero && facts.LastSummonedAt is { } last && facts.Now - last < rule.Cooldown)
            return Decision.Reject("CooldownActive");

        var aliveCapacity = rule.MaxAlive - facts.Living;
        if (aliveCapacity <= 0) return Decision.Reject("MaxAliveReached");
        var runBudget = facts.RunLimit - facts.SummonedInRun;
        if (runBudget <= 0) return Decision.Reject("RunSummonLimitReached");
        var sequenceCapacity = ushort.MaxValue - facts.UsedSequences;
        if (sequenceCapacity <= 0) return Decision.Reject("SequenceSpaceExhausted");

        var count = Math.Min(Math.Min(facts.Requested, aliveCapacity), Math.Min(runBudget, sequenceCapacity));
        return new(template, count, null);
    }
}
