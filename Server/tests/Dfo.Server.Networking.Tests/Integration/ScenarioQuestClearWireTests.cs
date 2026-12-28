using System.Buffers.Binary;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Data.Characters;
using Dfo.Server.Networking.Tests.Characterization;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Dfo.Server.Networking.Tests.Characterization.CharacterizationSteps;

namespace Dfo.Server.Networking.Tests.Integration;

[Collection(CharacterizationCollection.Name)]
public sealed class ScenarioQuestClearWireTests
{
    private const ushort ClearScenarioQuest = 0x0315;
    // The archive offers 1796 to every career from its minimum level, with no prerequisite quest.
    private const int QuestId = 1796;
    private const byte Quest1796MinimumLevel = 17;

    [PvfFact]
    public async Task An_offered_main_quest_clears_only_once_the_character_has_outgrown_it()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var host = await CharacterizationHost.StartAsync(null, ct);
        var ticket = await host.RegisterAndIssueTicketAsync("scenario-clear", ct);
        using var client = await host.ConnectAsync("scenario-clear", ct);
        await client.LoginAsync(ticket.MId, ticket.Ticket, ct);
        await client.CreateCharacterAsync("ScenarioOne", ct);
        await client.SelectCharacterAsync(ct, 0);
        await client.MoveToSharedAreaAsync(ct);
        var character = new CharacterId(client.WireUserId);

        await SetLevelAsync(Quest1796MinimumLevel);
        Assert.Empty(await ClearAsync());

        await SetLevelAsync(Quest1796MinimumLevel + 1);
        var frames = await ClearAsync();
        Assert.Equal([(byte)0, (byte)0, (byte)0], frames.Select(frame => frame.Selector));
        Assert.Equal([(ushort)0x023F, (ushort)0x0164, (ushort)0x0015], frames.Select(frame => frame.Type));
        Assert.Equal(1, frames[1].Body[4 + QuestId]);

        Assert.Empty(await ClearAsync());

        async Task SetLevelAsync(byte level) => await TestGameplay.RunAsync(host.Services, () =>
            TestUseCase.RunAsync(host.Services, async () =>
                await host.Services.GetRequiredService<ICharacterDomainService>().Get(character).SetLevelAsync(level, ct)));

        async Task<WireFrame[]> ClearAsync()
        {
            var before = client.Frames.Count();
            await client.SendAsync(ClearScenarioQuest, U32(QuestId), ct);
            await client.FenceAsync(ct);
            return [.. client.Frames.Skip(before).Where(frame => frame.Is(1, ClearScenarioQuest)
                || frame.Is(0, 0x000E) || frame.Is(0, 0x023F) || frame.Is(0, 0x0164) || frame.Is(0, 0x0015))];
        }
    }
}
