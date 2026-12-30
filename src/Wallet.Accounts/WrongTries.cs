using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>
/// The count of wrong passwords and wrong authenticator codes in a row, which locks sign-in
/// for <see cref="HolderSignIn.LockDuration"/> at <see cref="HolderSignIn.WrongTriesBeforeLock"/>
/// (ADR 0010), by the app's clock (ADR 0014).
/// </summary>
internal static class WrongTries
{
    /// <summary>Whether the account is locked at <paramref name="now"/>.</summary>
    public static bool IsLocked(DateTimeOffset? lockoutEnd, DateTimeOffset now) => lockoutEnd > now;

    // One statement, so the database's row lock counts tries sent at the same instant one
    // after another. The fifth starts the lock and sets the count back to zero; a try that
    // arrives once the lock has begun changes nothing.
    public static Task<int> CountAsync(AccountsDbContext context, long accountId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var lockEnds = now + HolderSignIn.LockDuration;
        return context.Accounts
            .Where(a => a.Id == accountId && (a.LockoutEnd == null || a.LockoutEnd <= now))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(
                        a => a.LockoutEnd,
                        a => a.AccessFailedCount + 1 >= HolderSignIn.WrongTriesBeforeLock ? (DateTimeOffset?)lockEnds : a.LockoutEnd)
                    .SetProperty(
                        a => a.AccessFailedCount,
                        a => a.AccessFailedCount + 1 >= HolderSignIn.WrongTriesBeforeLock ? 0 : a.AccessFailedCount + 1),
                cancellationToken);
    }
}
