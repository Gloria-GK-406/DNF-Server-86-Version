using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Users;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.World;

internal static class DungeonSelectionParty
{
    internal static void SeedCharacter(ShopFixture f, int characterId, int level, int[] completedQuests)
    {
        f.Sql($"""
            UPDATE characters SET level={level},exp={f.ExperienceForLevel((byte)level)} WHERE character_id={characterId};
            INSERT OR IGNORE INTO character_condition(character_id,pc_room_state) VALUES(1,0),(2,0),({characterId},0);
            INSERT OR IGNORE INTO character_pvp_record(character_id) VALUES(1),(2),({characterId});
            INSERT OR IGNORE INTO character_pvp_skill_state(character_id) VALUES(1),(2),({characterId});
            INSERT OR IGNORE INTO character_settings(character_id) VALUES(1),(2),({characterId});
            INSERT OR IGNORE INTO character_expert_job(character_id) VALUES(1),(2),({characterId});
            """);
        foreach (var questId in completedQuests)
            SeedCompletedQuest(f, characterId, questId);
    }

    internal static void SeedCompletedQuest(ShopFixture f, int characterId, int questId) =>
        f.Sql($"INSERT OR REPLACE INTO character_invisible_flags(character_id,slot_index,flag_value) VALUES({characterId},{questId},1)");

    internal static (SelectedSessionIdentity Session, NetworkConnectionContext Connection) AddOnlineCharacter(
        ShopFixture f, int accountId, int characterId, string name, int level, int[] completedQuests)
    {
        f.Sql($"""
            INSERT INTO accounts(account_id,m_id,cera) VALUES({accountId},'{name}',0);
            INSERT INTO characters(character_id,account_id,name,job,level,slot_index,exp)
                VALUES({characterId},{accountId},'{name}',12,{level},0,{f.ExperienceForLevel((byte)level)});
            INSERT INTO character_stats(character_id,carried_gold) VALUES({characterId},100000);
            INSERT INTO character_condition(character_id,pc_room_state) VALUES({characterId},0);
            INSERT INTO character_pvp_record(character_id) VALUES({characterId});
            INSERT INTO character_pvp_skill_state(character_id) VALUES({characterId});
            INSERT INTO character_settings(character_id) VALUES({characterId});
            INSERT INTO character_expert_job(character_id) VALUES({characterId});
            """);
        foreach (var questId in completedQuests)
            SeedCompletedQuest(f, characterId, questId);

        var conn = new NetworkConnectionContext(new($"peer-{characterId}"), NetworkEndpointKind.Game, 10011);
        f.Sender.Outbound.Connections.Add(conn);
        var registry = f.Services.GetRequiredService<OnlineStateRegistry>();
        return TestGameplay.Run(f.Services, () =>
        {
            var online = registry.RegisterConnection(conn).OnlineUserId;
            registry.Authenticate(online, new AccountId(accountId));
            var session = SelectedSessionIdentity.Create(new(accountId), new(characterId), conn.ConnectionId,
                registry.GetRequiredUser(online).Generation, 10011);
            registry.Select(session);
            registry.EnterWorld(session);
            f.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>().Begin(
                session, new CharacterPositionState(20, 2, 0, 0, 0), 100);
            f.Services.GetRequiredService<ITownAreaDomainService>().Enter(new TownAreaMember(
                session, new TownAreaKey(1, 0, 0), new CharacterPositionState(0, 0, 0, 0, 0), true));
            var containers = f.Services.GetRequiredService<ICharacterContainerDomainService>();
            var itemStore = f.Services.GetRequiredService<IItemDomainStore>();
            var txAccessor = f.Services.GetRequiredService<Dfo.Server.Abstractions.Transactions.IDomainTransactionAccessor>();
            var placementRules = f.Services.GetRequiredService<IItemPlacementRuleService>();
            var slotRules = f.Services.GetRequiredService<IItemSlotRuleService>();
            containers.Register(session.CharacterId, new PersistentItemContainer(
                ContainerId.ForCharacter(session.CharacterId, InventoryContainerType.Main),
                new(InventoryContainerType.Main, 0), itemStore, txAccessor, placementRules, slotRules));
            containers.Register(session.CharacterId, new PersistentItemContainer(
                ContainerId.ForCharacter(session.CharacterId, InventoryContainerType.Equipment),
                new(InventoryContainerType.Equipment, 0), itemStore, txAccessor, placementRules, slotRules));
            containers.Register(session.CharacterId, new PersistentItemContainer(
                ContainerId.ForAccount(session.AccountId, InventoryContainerType.SharedMaterial),
                new(InventoryContainerType.SharedMaterial, 11), itemStore, txAccessor, placementRules, slotRules));
            return (session, conn);
        });
    }

    internal static void FormParty(IServiceProvider services, SelectedSessionIdentity leader, SelectedSessionIdentity member)
    {
        TestGameplay.Run(services, () =>
        {
            var party = services.GetRequiredService<IPartyService>();
            var scope = new PartyDirectoryScope(11, 20, 2);
            var first = new PartyCharacterSnapshot(leader.AccountId, leader.CharacterId, leader.WireUserId, scope);
            var second = new PartyCharacterSnapshot(member.AccountId, member.CharacterId, member.WireUserId, scope);
            Assert.True(party.RequestInvite(first, second, new(0, 0, 0, 0)).Succeeded);
            Assert.True(party.AcceptInvite(second, first).Succeeded);
        });
    }
}
