using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>
/// What a sign-in came to: a new session and whether it can only enrol, or a refusal that
/// says nothing of why.
/// </summary>
public sealed record SignInResult(StartedSession? Session, bool EnrolmentRequired)
{
    public static SignInResult Refused { get; } = new(null, false);
}

/// <summary>
/// A Holder signs in with the Username and the password (BRD 3.1, ADR 0010). A wrong name, a
/// wrong password, a locked account and an Operator are refused alike, and an unknown name
/// costs the same password-hashing work as a known one. Five wrong passwords in a row lock
/// sign-in for 15 minutes by the app's clock (ADR 0014); tries during the lock do not make it
/// longer, and after it the count starts again. Identity's own lockout reads the system
/// time, so it stays off and the count is kept here.
/// </summary>
public sealed class HolderSignIn(
    AccountsDbContext context,
    IPasswordHasher<Account> hasher,
    SessionStore sessions,
    TimeProvider clock)
{
    /// <summary>How many wrong passwords in a row lock sign-in.</summary>
    public const int WrongTriesBeforeLock = 5;

    /// <summary>How long sign-in stays locked.</summary>
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);

    // A hash checked against when there is no account to check, so a refusal for an
    // unknown name costs the same hashing work as one for a wrong password.
    private static readonly Lazy<string> StandInHash = new(() =>
        new PasswordHasher<Account>().HashPassword(null!, "stand-in for an unknown name"));

    public async Task<SignInResult> SignInAsync(string? username, SensitiveValue? password, CancellationToken cancellationToken)
    {
        var account = Username.TryNormalize(username, out var name)
            ? await context.Accounts
                .AsNoTracking()
                .Where(a => a.UserName == name)
                .Select(a => new { a.Id, a.Kind, a.PasswordHash, a.LockoutEnd })
                .SingleOrDefaultAsync(cancellationToken)
            : null;

        // Hashing work is done in every case, before anything else is decided.
        var canBeChecked = account is { Kind: AccountKind.Holder, PasswordHash: not null };
        var passwordIsRight = Verify(canBeChecked ? account!.PasswordHash! : StandInHash.Value, password);
        if (!canBeChecked)
        {
            return SignInResult.Refused;
        }

        var now = clock.GetUtcNow();
        if (account!.LockoutEnd > now)
        {
            return SignInResult.Refused;
        }

        if (!passwordIsRight)
        {
            await CountWrongTryAsync(account.Id, now, cancellationToken);
            return SignInResult.Refused;
        }

        // The count goes back to zero, unless a lock began since the read above.
        var reset = await context.Accounts
            .Where(a => a.Id == account.Id && (a.LockoutEnd == null || a.LockoutEnd <= now))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.AccessFailedCount, 0), cancellationToken);
        if (reset == 0)
        {
            return SignInResult.Refused;
        }

        // No Holder has enrolled an authenticator app yet, so every session can only enrol.
        const bool enrolmentRequired = true;
        var session = await sessions.StartAsync(account.Id, enrolOnly: enrolmentRequired, cancellationToken);
        return new SignInResult(session, enrolmentRequired);
    }

    private bool Verify(string hash, SensitiveValue? password) =>
        hasher.VerifyHashedPassword(null!, hash, password?.Reveal() ?? string.Empty) != PasswordVerificationResult.Failed;

    // One statement, so the database's row lock counts tries sent at the same instant one
    // after another. The fifth starts the lock and sets the count back to zero; a try that
    // arrives once the lock has begun changes nothing.
    private Task<int> CountWrongTryAsync(long accountId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var lockEnds = now + LockDuration;
        return context.Accounts
            .Where(a => a.Id == accountId && (a.LockoutEnd == null || a.LockoutEnd <= now))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(
                        a => a.LockoutEnd,
                        a => a.AccessFailedCount + 1 >= WrongTriesBeforeLock ? (DateTimeOffset?)lockEnds : a.LockoutEnd)
                    .SetProperty(
                        a => a.AccessFailedCount,
                        a => a.AccessFailedCount + 1 >= WrongTriesBeforeLock ? 0 : a.AccessFailedCount + 1),
                cancellationToken);
    }
}
