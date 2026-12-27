using Dfo.Server.Abstractions.Authentication;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Authentication;

namespace Dfo.Server.Application.Authentication;

/// <remarks>
/// The account read is a plain read outside any transaction (spec appendix B, read-only SQLite); the account
/// CMD reads the record again under its write intent and refuses to trust a changed one.
/// </remarks>
internal sealed class LauncherCredentialReader(
    IAuthenticationPersistence persistence, IPasswordCredentialRuleService passwords,
    AuthenticationRuleService rules, PasswordComputationLimiter limiter) : ILauncherCredentialReader
{
    public async ValueTask<RegistrationPreparation> PrepareRegistrationAsync(string loginId, string password, CancellationToken cancellationToken)
    {
        var errors = rules.Validate(loginId, password, registration: true);
        if (errors.Count != 0) return new(null, errors);
        var record = await limiter.RunAsync(() => passwords.Hash(password), cancellationToken).ConfigureAwait(false);
        return new(new PreparedRegistration(loginId, record));
    }

    public async ValueTask<LoginVerification> VerifyLoginAsync(string loginId, string password, CancellationToken cancellationToken)
    {
        var errors = rules.Validate(loginId, password, registration: false);
        if (errors.Count != 0) return new(AuthenticationStatus.InvalidRequest, FieldErrors: errors);
        var (account, rehash) = await VerifyAccountAsync(loginId, password, cancellationToken).ConfigureAwait(false);
        if (account is null) return new(AuthenticationStatus.InvalidCredentials);
        var replacement = rehash
            ? await limiter.RunAsync(() => passwords.Hash(password), cancellationToken).ConfigureAwait(false)
            : null;
        return new(AuthenticationStatus.Success, new VerifiedLogin(loginId, account.AccountId, account.PasswordHash, replacement));
    }

    public async ValueTask<PasswordChangePreparation> PreparePasswordChangeAsync(
        string loginId, string oldPassword, string newPassword, CancellationToken cancellationToken)
    {
        var errors = rules.ValidatePasswordChange(loginId, oldPassword, newPassword);
        if (errors.Count != 0) return new(AuthenticationStatus.InvalidRequest, FieldErrors: errors);
        var (account, _) = await VerifyAccountAsync(loginId, oldPassword, cancellationToken).ConfigureAwait(false);
        if (account is null) return new(AuthenticationStatus.InvalidCredentials);
        var record = await limiter.RunAsync(() => passwords.Hash(newPassword), cancellationToken).ConfigureAwait(false);
        return new(AuthenticationStatus.Success, new PreparedPasswordChange(loginId, account.AccountId, account.PasswordHash, record));
    }

    private async ValueTask<(AccountRecord? Account, bool Rehash)> VerifyAccountAsync(
        string loginId, string password, CancellationToken cancellationToken)
    {
        var account = await persistence.FindAsync(loginId, cancellationToken).ConfigureAwait(false);
        return await limiter.RunAsync<(AccountRecord?, bool)>(() =>
        {
            if (account is null)
            {
                passwords.VerifyDummy(password);
                return (null, false);
            }
            var check = passwords.Verify(account.PasswordHash, password);
            var migrate = check == PasswordCheck.Failed && rules.MayMigrate(account.AccountId)
                && PasswordCredentialService.VerifyLegacyMd5(account.PasswordHash, password);
            if (check == PasswordCheck.Failed && !migrate) return (null, false);
            return (account, migrate || check == PasswordCheck.RehashNeeded);
        }, cancellationToken).ConfigureAwait(false);
    }
}
