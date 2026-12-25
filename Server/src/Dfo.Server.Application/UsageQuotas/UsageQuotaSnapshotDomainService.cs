using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.UsageQuotas;

internal sealed class UsageQuotaSnapshotDomainService(IUsageQuotaDomainService quotas,
    IItemUsageDomainService items, IPremiumServiceDomainService premiums,
    IPremiumServiceUsageDomainService premiumUsage, TimeProvider clock, IDimensionDungeonDomainService dimensions,
    ILostLandDungeonDomainService lostLand, IMoroLaboratoryEntryDomainService moroLaboratory, IRoundTableDungeonDomainService roundTable,
    IBattleshipGraciaDomainService battleship,
    IThreeKingdomsDungeonDomainService threeKingdoms,
    IGothicPartyDungeonDomainService gothicParty,
    IDespairTowerDomainService despair, IDailyResetRuleService daily, IHerasQuotaDomainService heras, IAltarDungeonDomainService altars, ITournamentDungeonDomainService tournaments, IGoldSilverHornDomainService goldSilverHorn, IReviveCoinDomainService reviveCoins, IEpicRoadAccessDomainService epicRoad,
    IAntonConquestDomainService antonConquest) : IUsageQuotaSnapshotDomainService
{
    public async ValueTask<UsageQuotaSnapshot> ReadAsync(AccountId accountId, CharacterId characterId,
        UsageQuotaFamily family, CancellationToken cancellationToken)
    {
        var at = clock.GetUtcNow();
        return UsageQuotaFamilies.ClientView(family) switch
        {
            UsageQuotaClientView.None => new(at, [], null, [], null),
            UsageQuotaClientView.MoroLaboratory => new(at, [], null, [], null, MoroLaboratoryRemaining:
                await moroLaboratory.ReadRemainingEntriesAtAsync(characterId, at, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.RoundTable => new(at, [], null, [], null, RoundTable:
                await roundTable.ReadStateAsync(characterId, at, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.BattleshipGracia => new(at, [], null, [], null)
            {
                BattleshipGracia = await battleship.RemainingAsync(characterId, at, cancellationToken).ConfigureAwait(false),
            },
            UsageQuotaClientView.GothicParty => new(at, [], null, [], null, GothicParty:
                await gothicParty.ReadQuotaAtAsync(characterId, at, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.EpicRoad => new(at, [], null, [], null)
            {
                EpicRoadRemaining = await epicRoad.RemainingAsync(accountId, at, cancellationToken).ConfigureAwait(false),
            },
            UsageQuotaClientView.LostLand => new(at, [], null, [], null, LostLand:
                await lostLand.ReadQuotaAtAsync(characterId, at, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.ReviveCoin => new(at, [], null, [], null, ReviveCoinClaimed:
                await reviveCoins.ClaimedAsync(characterId, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.GoldSilverHorn => new(at, [], null, [], null, GoldSilverHorn:
                await goldSilverHorn.ReadQuotaAsync(characterId, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.HerasDungeon => new(at, [], null, [], null, Heras:
                await heras.ReadQuotaAsync(characterId, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.ThreeKingdoms => new(at, [], null, [], null, ThreeKingdoms:
                await threeKingdoms.ReadRemainingAsync(characterId, at, cancellationToken).ConfigureAwait(false),
                ThreeKingdomsProgress: await threeKingdoms.ReadProgressAsync(characterId, at, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.TournamentDungeon => new(at, [], null, [], null, Tournaments:
                await tournaments.ReadQuotaAsync(characterId, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.AltarDungeon => new(at, [], null, [], null, Altars:
                await altars.ReadQuotaAsync(characterId, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.DespairTower => new(at, [], null, [], null, Despair:
                await despair.ReadStatusAsync(characterId, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.DimensionDungeon => new(at, [], null, [], null,
                await dimensions.ReadQuotaAsync(characterId, cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.Consumable => new(at,
                await items.GetSnapshotAtAsync(characterId, at, cancellationToken).ConfigureAwait(false), null, [], null),
            UsageQuotaClientView.Premium => new(at, [],
                new(await premiums.For(accountId).ReadAtAsync(at, cancellationToken).ConfigureAwait(false)),
                await premiumUsage.ReadAtAsync(characterId, at, cancellationToken).ConfigureAwait(false), null),
            UsageQuotaClientView.MirrorDungeon => new(at, [], null, [],
                await quotas.ReadMirrorAsync(characterId,
                    daily.PeriodDay(at), cancellationToken).ConfigureAwait(false)),
            UsageQuotaClientView.AntonConquest => new(at, [], null, [], null)
            {
                AntonConquest = await antonConquest.ReadAllSyncStatesAsync(characterId, at, cancellationToken).ConfigureAwait(false),
            },
        };
    }
}

internal sealed class UsageQuotaNotificationSubscriber(IEventService events) : IDomainEventSubscriber<UsageQuotaChanged>
{
    public async ValueTask HandleAsync(DomainEventEnvelope<UsageQuotaChanged> message, CancellationToken cancellationToken)
    {
        _ = await events.ProjectAsync(new NotificationAudience.TheseCharacters([message.Payload.CharacterId]),
            new UsageQuotaViewChanged(message.Payload.CharacterId, message.Payload.Family), cancellationToken).ConfigureAwait(false);
    }
}
