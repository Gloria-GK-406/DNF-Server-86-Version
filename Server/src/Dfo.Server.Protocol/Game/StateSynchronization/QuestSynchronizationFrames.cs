using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;

namespace Dfo.Server.Protocol.Game.StateSynchronization;

internal static class QuestSynchronizationFrames
{
    public static void Append(
        ICollection<IGameServerMessage> frames,
        AcceptedQuestProgressMessage? progress,
        QuestVisibilityMessage? visibility)
    {
        // A21 recalculates clear-quest dependencies on 0x0164 using the active list from 0x023F.
        if (progress is not null) frames.Add(progress);
        if (visibility is not null) frames.Add(visibility);
    }

    public static IReadOnlyList<IServerNetworkMessage> FromLog(
        IReadOnlyList<ClearedQuest> cleared, IReadOnlyList<CarriedQuest> carried)
    {
        var flags = new byte[30_000];
        foreach (var quest in cleared)
            if ((uint)quest.QuestId < flags.Length) flags[quest.QuestId] = quest.Mark;
        var frames = new List<IGameServerMessage>(2);
        Append(frames,
            new AcceptedQuestProgressMessage([.. carried.OrderBy(quest => quest.Slot)
                .Select(quest => new AcceptedQuestProgressState(
                    checked((ushort)quest.QuestId), unchecked((uint)quest.TriggerValue)))]),
            new QuestVisibilityMessage(flags));
        return frames;
    }
}
