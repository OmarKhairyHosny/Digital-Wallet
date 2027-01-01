using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>How setting an Operator's first password ended.</summary>
public enum FirstPasswordOutcome
{
    /// <summary>The new password is set and the one-time password no longer works.</summary>
    Done,

    /// <summary>
    /// The new password breaks the password rule, or is the one-time password itself: nothing
    /// changed.
    /// </summary>
    PasswordInvalid,

    /// <summary>
    /// The current password is wrong or has ended, or the account is locked: nothing else
    /// changed.
    /// </summary>
    WrongCurrentPassword,

    /// <summary>The account has no one-time password to change: the first password is already set.</summary>
    NotFirstSignIn,
}

/// <summary>
/// At the first sign-in an Operator replaces the one-time password with a password of their
/// own (stories 33 and 34, "Decisions for M2" on #1). It takes the one-time password as the
/// current password and no code, since none exists yet. The new password follows the rule of
/// sign-up (<see cref="Password"/>). A wrong current password counts towards the sign-in lock
/// that <see cref="AccountSignIn"/> keeps; while the lock lasts a right one is refused too.
/// The session it came with stays usable, so enrolment comes next; every other session of the
/// account ends in the same transaction as the password is set. Times come from the app's
/// clock (ADR 0014).
/// </summary>
public sealed class OperatorFirstPassword(
    AccountsDbContext context, IPasswordHasher<Account> hasher, SessionStore sessions, TimeProvider clock)
{
    /// <param name="keptSessionId">The session the request came with: the one that stays.</param>
    public async Task<FirstPasswordOutcome> SetAsync(
        long accountId,
        long keptSessionId,
        SensitiveValue? currentPassword,
        SensitiveValue? newPassword,
        CancellationToken cancellationToken)
    {
        var account = await context.Accounts
            .AsNoTracking()
            .Where(a => a.Id == accountId)
            .Select(a => new { a.Kind, a.MustChangePassword, a.PasswordHash, a.PasswordExpiresAt, a.LockoutEnd })
            .SingleAsync(cancellationToken);
        if (account is not { Kind: AccountKind.Operator, MustChangePassword: true, PasswordHash: not null })
        {
            return FirstPasswordOutcome.NotFirstSignIn;
        }

        if (!Password.IsValid(newPassword))
        {
            return FirstPasswordOutcome.PasswordInvalid;
        }

        var now = clock.GetUtcNow();
        if (WrongTries.IsLocked(account.LockoutEnd, now))
        {
            return FirstPasswordOutcome.WrongCurrentPassword;
        }

        var isRight = account.PasswordExpiresAt > now
            && hasher.VerifyHashedPassword(null!, account.PasswordHash, currentPassword?.Reveal() ?? string.Empty)
                != PasswordVerificationResult.Failed;
        if (!isRight)
        {
            await WrongTries.CountAsync(context, accountId, now, cancellationToken);
            return FirstPasswordOutcome.WrongCurrentPassword;
        }

        // The one-time password again would keep it working, with its end of validity gone.
        if (string.Equals(newPassword!.Reveal(), currentPassword?.Reveal(), StringComparison.Ordinal))
        {
            return FirstPasswordOutcome.PasswordInvalid;
        }

        var newHash = hasher.HashPassword(null!, newPassword!.Reveal());
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        // The same conditions as read above, so a one-time password replaced, a lock begun,
        // a removal or another first password set since then leaves everything as it is.
        var changed = await context.Accounts
            .Where(a => a.Id == accountId
                && a.MustChangePassword
                && a.RemovedAt == null
                && a.PasswordHash == account.PasswordHash
                && (a.LockoutEnd == null || a.LockoutEnd <= now))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(a => a.PasswordHash, newHash)
                    .SetProperty(a => a.PasswordExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(a => a.MustChangePassword, false),
                cancellationToken);
        if (changed != 1)
        {
            return FirstPasswordOutcome.WrongCurrentPassword;
        }

        // Any other session was opened with the one-time password, by whoever had it: it ends
        // with the password, so only the session that set the new one can enrol.
        await sessions.EndAllExceptAsync(accountId, keptSessionId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return FirstPasswordOutcome.Done;
    }
}
