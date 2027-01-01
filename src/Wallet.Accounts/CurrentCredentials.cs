using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>
/// The check a signed-in Holder or Operator passes before changing their password or their
/// authenticator app (story 30, ADR 0010): the current password and exactly one second
/// factor, either a <c>code</c> from the app or a <c>recoveryCode</c>. A code or recovery code
/// used here is used up, as at sign-in (<see cref="AccountSignIn"/>). A wrong password, a wrong
/// code, no second factor or both at once count towards the same sign-in lock as a wrong
/// sign-in; while the lock lasts, right ones are refused too. A right check does not set the
/// count back to zero: only a complete sign-in does. Times come from the app's clock (ADR 0014).
/// </summary>
public sealed class CurrentCredentials(
    AccountsDbContext context,
    IPasswordHasher<Account> hasher,
    IAuthenticatorSecretProtector protector,
    TimeProvider clock)
{
    /// <summary>
    /// Checks the credentials and, if they are right, uses up the code or recovery code and
    /// runs <paramref name="change"/>, all in one transaction: either the code is used up and
    /// the change is made, or neither is.
    /// </summary>
    /// <param name="change">
    /// The change the check guards. It is given the hash of the password that was checked, so
    /// it can make its change only while that is still the password; it returns whether it
    /// made the change. When it returns false, nothing is kept.
    /// </param>
    /// <returns>Whether the credentials were right and the change was made.</returns>
    public async Task<bool> ChangeWithAsync(
        long accountId,
        SensitiveValue? currentPassword,
        SensitiveValue? code,
        SensitiveValue? recoveryCode,
        Func<string, CancellationToken, Task<bool>> change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var account = await context.Accounts
            .AsNoTracking()
            .Where(a => a.Id == accountId)
            .Select(a => new
            {
                a.PasswordHash,
                a.PasswordExpiresAt,
                a.LockoutEnd,
                a.TwoFactorEnabled,
                a.AuthenticatorSecret,
                a.AuthenticatorLastStep,
            })
            .SingleAsync(cancellationToken);

        // A removed Operator has no password, and a password past its end of validity works
        // nowhere: neither can be checked.
        var now = clock.GetUtcNow();
        if (account.PasswordHash is null || account.PasswordExpiresAt <= now || WrongTries.IsLocked(account.LockoutEnd, now))
        {
            return false;
        }

        var passwordIsRight = hasher.VerifyHashedPassword(null!, account.PasswordHash, currentPassword?.Reveal() ?? string.Empty)
            != PasswordVerificationResult.Failed;
        var factorsGiven = (code is null ? 0 : 1) + (recoveryCode is null ? 0 : 1);
        if (!passwordIsRight || factorsGiven != 1 || !account.TwoFactorEnabled)
        {
            await WrongTries.CountAsync(context, accountId, now, cancellationToken);
            return false;
        }

        return code is not null
            ? await ChangeWithCodeAsync(
                accountId, account.PasswordHash, account.AuthenticatorSecret!, account.AuthenticatorLastStep, code, now, change, cancellationToken)
            : await ChangeWithRecoveryCodeAsync(accountId, account.PasswordHash, recoveryCode!, now, change, cancellationToken);
    }

    // The step is written only if it is later than the last one used, so of two uses of the
    // same code at the same instant, here or at sign-in, the database's row lock lets exactly
    // one through. The same update holds the account's row until the change is committed.
    private async Task<bool> ChangeWithCodeAsync(
        long accountId,
        string checkedHash,
        string storedSecret,
        long? lastUsedStep,
        SensitiveValue code,
        DateTimeOffset now,
        Func<string, CancellationToken, Task<bool>> change,
        CancellationToken cancellationToken)
    {
        if (!AuthenticatorCode.TryMatch(protector.Unprotect(storedSecret), code, now, lastUsedStep, out var step))
        {
            await WrongTries.CountAsync(context, accountId, now, cancellationToken);
            return false;
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var used = await context.Accounts
            .Where(a => a.Id == accountId
                && a.PasswordHash == checkedHash
                && a.TwoFactorEnabled
                && a.AuthenticatorSecret == storedSecret
                && (a.LockoutEnd == null || a.LockoutEnd <= now)
                && (a.AuthenticatorLastStep == null || a.AuthenticatorLastStep < step))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.AuthenticatorLastStep, step), cancellationToken);
        if (used != 1 || !await change(checkedHash, cancellationToken))
        {
            return false;
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    // The recovery code's row is deleted, which takes its lock, so of two uses of the same
    // recovery code at the same instant only one deletes it. A lock begun or a password
    // changed since the account was read rolls the delete back, so the code still works.
    private async Task<bool> ChangeWithRecoveryCodeAsync(
        long accountId,
        string checkedHash,
        SensitiveValue recoveryCode,
        DateTimeOffset now,
        Func<string, CancellationToken, Task<bool>> change,
        CancellationToken cancellationToken)
    {
        var hash = RecoveryCodes.Hash(recoveryCode);
        await using (var transaction = await context.Database.BeginTransactionAsync(cancellationToken))
        {
            var deleted = await context.RecoveryCodes
                .Where(c => c.AccountId == accountId && c.CodeHash == hash)
                .ExecuteDeleteAsync(cancellationToken);
            if (deleted == 1)
            {
                if (!await StillAsCheckedAsync(accountId, checkedHash, now, cancellationToken)
                    || !await change(checkedHash, cancellationToken))
                {
                    return false;
                }

                await transaction.CommitAsync(cancellationToken);
                return true;
            }
        }

        await WrongTries.CountAsync(context, accountId, now, cancellationToken);
        return false;
    }

    // Whether the password is still the one checked and no lock has begun. The update changes
    // no value; it takes the account's row lock, held until the transaction ends.
    private async Task<bool> StillAsCheckedAsync(
        long accountId, string checkedHash, DateTimeOffset now, CancellationToken cancellationToken) =>
        await context.Accounts
            .Where(a => a.Id == accountId
                && a.PasswordHash == checkedHash
                && a.TwoFactorEnabled
                && (a.LockoutEnd == null || a.LockoutEnd <= now))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.AccessFailedCount, a => a.AccessFailedCount), cancellationToken) == 1;
}
