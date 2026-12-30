using Dfo.Server.Application.Pvp;
using Dfo.Server.Data.Characters;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Characters;

public sealed class DuelGrantRecoveryTests
{
    [PvfTheory]
    [InlineData(1, 2, 34)]
    [InlineData(3, 4, 91)]
    [InlineData(6, 3, 83)]
    public async Task ReentryAddsMissingGrantsWithoutReplacingEitherBuild(byte job, byte grow, int mastery)
    {
        await using var f = new LearningFixture(useArchive: true);
        await f.SeedAsync();
        f.Sql("INSERT INTO character_pvp_skill_state(character_id,skills_initialized) VALUES(71,0)");
        var profile = f.Services.GetRequiredService<PvpSkillInitializer>();
        var character = new ActiveCharacterState(new(new(71), 0, [], job, 0), new(10, 0),
            new(0, 0), new(1, 1, 0, 0, 0), DateTimeOffset.UnixEpoch);
        async Task Enter(byte career)
        {
            await TestGameplay.RunAsync(f.Services, async () =>
            {
                await using var tx = f.Scope.Begin();
                await profile.InitializeAsync(new(1), character with
                {
                    Identity = character.Identity with { GrowType = career },
                    Progression = new(career == 0 ? (byte)10 : (byte)86, 0),
                }, default);
                await tx.CommitAsync(default);
            });
        }

        await Enter(0);
        f.Sql($"""
            DELETE FROM character_skills WHERE character_id=71 AND mode='pvp' AND skill_id={mastery};
            UPDATE character_skills SET skill_id=60000,level=7,extra_values=X'0102'
            WHERE character_id=71 AND mode='pvp' AND slot=(SELECT MIN(slot) FROM character_skills WHERE character_id=71 AND mode='pvp');
            """);
        var manualSlot = f.Scalar("SELECT MIN(slot) FROM character_skills WHERE mode='pvp' AND skill_id=60000");
        await Enter(grow);
        await Enter(new CharacterCareer(job, grow, 2).PackedGrowType);
        var count = f.Scalar("SELECT COUNT(*) FROM character_skills WHERE mode='pvp'");
        await Enter(new CharacterCareer(job, grow, 2).PackedGrowType);
        Assert.Equal(count, f.Scalar("SELECT COUNT(*) FROM character_skills WHERE mode='pvp'"));
        Assert.Equal(2, f.Scalar($"SELECT COUNT(DISTINCT page_index) FROM character_skills WHERE mode='pvp' AND skill_id={mastery} AND level>0"));
        var grants = await f.Services.GetRequiredService<Dfo.Server.Abstractions.Characters.ICharacterEntryPreparationRuleService>()
            .InitialDuelSkillPagesAsync(job, new CharacterCareer(job, grow, 2).PackedGrowType, 86, default);
        foreach (var page in grants)
        foreach (var skill in page.Skills)
            Assert.Equal(1, f.Scalar($"SELECT COUNT(*) FROM character_skills WHERE mode='pvp' AND page_index={page.PageIndex} AND skill_id={skill.SkillId}"));
        Assert.Equal(2, f.Scalar($"SELECT COUNT(*) FROM character_skills WHERE mode='pvp' AND slot={manualSlot} AND skill_id=60000 AND level=7 AND extra_values=X'0102'"));
        Assert.Equal(2, f.Scalar("SELECT COUNT(*) FROM character_skills WHERE character_id=71 AND mode='pve' AND skill_id=1"));
        Assert.Equal(5, f.Scalar("SELECT bonus_sp FROM characters WHERE character_id=71"));
    }
}
