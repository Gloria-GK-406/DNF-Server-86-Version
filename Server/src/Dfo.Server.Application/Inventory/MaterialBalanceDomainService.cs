using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

/// <summary>Balance-backed materials never allocate an item identity or a physical slot.</summary>
internal sealed class MaterialBalanceDomainService(ICharacterDomainService characters,
    IAccountWalletDomainService wallets, IDomainTransactionAccessor transactions, IEventService events)
{
    internal static AccountCurrency Currency(int itemId) => itemId switch
    {
        SpecialItemIds.TokenCera => AccountCurrency.TokenCera,
        SpecialItemIds.HappyTokenCera => AccountCurrency.HappyTokenCera,
        _ => throw new ArgumentOutOfRangeException(nameof(itemId)),
    };

    private static int Count(AccountCeraBalances wallet, AccountCurrency currency) =>
        currency == AccountCurrency.TokenCera ? wallet.TokenCera : wallet.HappyTokenCera;

    public async ValueTask<int> CountAsync(AccountId account, CharacterId character, int itemId, CancellationToken ct)
    {
        if (itemId == SpecialItemIds.Gold) return await characters.Get(character).GoldAsync(ct).ConfigureAwait(false);
        return Count(await wallets.ReadAsync(account, ct).ConfigureAwait(false)
            ?? throw new WalletException(WalletRejection.MissingAccount), Currency(itemId));
    }

    public async ValueTask<(int Total, int Added)> AddAsync(AccountId account, CharacterId character, int itemId, int count,
        CancellationToken ct, bool allowPartialGold = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var tx = Transaction;
        if (itemId == SpecialItemIds.Gold)
        {
            var owner = characters.Get(character);
            var before = await owner.GoldAsync(ct).ConfigureAwait(false);
            var after = await owner.AddGoldAsync(count, ct).ConfigureAwait(false);
            if (!allowPartialGold && (long)after - before != count)
            {
                tx.RequireRollback();
                throw new ContainerAdditionException(ContainerAdditionFailure.NoRoom);
            }
            return (after, Math.Max(0, after - before));
        }

        var currency = Currency(itemId);
        try
        {
            var change = await wallets.AddAsync(account, currency, count, ct).ConfigureAwait(false);
            await events.EnqueueAsync(new MaterialWalletChanged(account), ct).ConfigureAwait(false);
            return (Count(change.After, currency), count);
        }
        catch (WalletException error) when (error.Rejection == WalletRejection.BalanceLimit)
        {
            throw new ContainerAdditionException(ContainerAdditionFailure.NoRoom);
        }
    }

    public async ValueTask<bool> TryConsumeAsync(AccountId account, CharacterId character, int itemId, int count, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        _ = Transaction;
        if (itemId == SpecialItemIds.Gold)
            return await characters.Get(character).TrySpendGoldAsync(count, ct).ConfigureAwait(false) is not null;
        try { await wallets.SpendAsync(account, Currency(itemId), count, ct).ConfigureAwait(false); }
        catch (WalletException error) when (error.Rejection == WalletRejection.InsufficientFunds) { return false; }
        await events.EnqueueAsync(new MaterialWalletChanged(account), ct).ConfigureAwait(false);
        return true;
    }

    private IDomainTransaction Transaction => transactions.Current
        ?? throw new InvalidOperationException("Material mutations require a domain transaction.");
}
