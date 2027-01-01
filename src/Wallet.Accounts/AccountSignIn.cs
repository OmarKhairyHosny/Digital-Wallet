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
/// A Holder or an Operator signs in with the name and the password (BRD 3.1, ADR 0010); both
/// kinds share this one sign-in, lockout and count (ADR 0011). An account that has not
/// enrolled an authenticator app gets a session that can only enrol: an Operator's first
/// sign-in, with the one-time password, is such a sign-in too. An account that has enrolled
/// also gives one second factor, either a <c>code</c> from the app or a <c>recoveryCode</c>,
/// and gets a full session of its kind; each code works once. A wrong name, a wrong password,
/// a password past its end of validity (an Operator's one-time password after 24 hours), a
/// removed Operator, a wrong or missing code, both kinds of code at once and a locked account
/// are refused alike, and an unknown name costs the same password-hashing work as a known one.
/// Wrong passwords and wrong codes share one count: five in a row lock sign-in for 15 minutes
/// by the app's clock (ADR 0014); tries during the lock do not make it longer, and after it
/// the count starts again. Only a complete sign-in sets the count back to zero. Identity's
/// own lockout reads the system time, so it stays off and the count is kept here.
/// </summary>
public sealed class AccountSignIn(
    AccountsDbContext context,
    IPasswordHasher<Account> hasher,
    IAuthenticatorSecretProtector protector,
    SessionStore sessions,
    TimeProvider clock)
{
    /// <summary>How many wrong passwords or codes in a row lock sign-in.</summary>
    public const int WrongTriesBeforeLock = 5;

    /// <summary>How long sign-in stays locked.</summary>
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);

    // A hash checked against when there is no account to check, so a refusal for an
    // unknown name costs the same hashing work as one for a wrong password.
    private static readonly Lazy<string> StandInHash = new(() =>
        new PasswordHasher<Account>().HashPassword(null!, "stand-in for an unknown name"));

    public async Task<SignInResult> SignInAsync(
        string? username,
        SensitiveValue? password,
        SensitiveValue? code,
        SensitiveValue? recoveryCode,
        CancellationToken cancellationToken)
    {
        var account = Username.TryNormalize(username, out var name)
            ? await context.Accounts
                .AsNoTracking()
                .Where(a => a.UserName == name)
                .Select(a => new
                {
                    a.Id,
                    a.PasswordHash,
                    a.PasswordExpiresAt,
                    a.LockoutEnd,
                    a.TwoFactorEnabled,
                    a.AuthenticatorSecret,
                    a.AuthenticatorLastStep,
                })
                .SingleOrDefaultAsync(cancellationToken)
            : null;

        // Hashing work is done in every case, before anything else is decided. A removed
        // Operator has no password, so it cannot be checked.
        var canBeChecked = account is { PasswordHash: not null };
        var passwordIsRight = Verify(canBeChecked ? account!.PasswordHash! : StandInHash.Value, password);
        if (!canBeChecked)
        {
            return SignInResult.Refused;
        }

        var now = clock.GetUtcNow();
        if (WrongTries.IsLocked(account!.LockoutEnd, now) || HasEnded(account.PasswordExpiresAt, now))
        {
            return SignInResult.Refused;
        }

        // An account that has enrolled gives exactly one second factor; one who has not, none.
        // Anything else, like a wrong password, counts as a wrong try and tells nothing.
        var factorsGiven = (code is null ? 0 : 1) + (recoveryCode is null ? 0 : 1);
        var factorsWanted = account.TwoFactorEnabled ? 1 : 0;
        if (!passwordIsRight || factorsGiven != factorsWanted)
        {
            await WrongTries.CountAsync(context, account.Id, now, cancellationToken);
            return SignInResult.Refused;
        }

        if (!account.TwoFactorEnabled)
        {
            var enrolOnly = await StartEnrolOnlyAsync(account.Id, account.PasswordHash!, now, cancellationToken);
            return enrolOnly is null ? SignInResult.Refused : new SignInResult(enrolOnly, EnrolmentRequired: true);
        }

        var full = code is not null
            ? await SignInWithCodeAsync(
                account.Id, account.PasswordHash!, account.AuthenticatorSecret!, account.AuthenticatorLastStep, code, now, cancellationToken)
            : await SignInWithRecoveryCodeAsync(account.Id, account.PasswordHash!, recoveryCode!, now, cancellationToken);
        return full is null ? SignInResult.Refused : new SignInResult(full, EnrolmentRequired: false);
    }

    // The count is set back to zero and the session started at once, and only while the
    // password is still the one just checked and no app is enrolled. So a password replaced
    // since the read above, such as an Operator's first password set while this sign-in used
    // the one-time password, starts no session: the update either finds the new password and
    // changes nothing, or holds the row until this session is saved, and the change that
    // replaces the password then ends it with the account's other sessions.
    private async Task<StartedSession?> StartEnrolOnlyAsync(
        long accountId, string checkedHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var reset = await context.Accounts
            .Where(a => a.Id == accountId
                && a.PasswordHash == checkedHash
                && !a.TwoFactorEnabled
                && (a.LockoutEnd == null || a.LockoutEnd <= now))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.AccessFailedCount, 0), cancellationToken);
        if (reset != 1)
        {
            return null;
        }

        var session = await sessions.StartAsync(accountId, enrolOnly: true, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return session;
    }

    // The code is used up, the count set back to zero and the session started at once. The
    // step is written only if it is later than the last one used, so of two sign-ins with the
    // same code at the same instant the database's row lock lets exactly one through. As for
    // an enrol-only session, it happens only while the password is still the one just checked,
    // so a sign-in that overlaps a password change starts no session that outlives the change.
    private async Task<StartedSession?> SignInWithCodeAsync(
        long accountId,
        string checkedHash,
        string storedSecret,
        long? lastUsedStep,
        SensitiveValue code,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!AuthenticatorCode.TryMatch(protector.Unprotect(storedSecret), code, now, lastUsedStep, out var step))
        {
            await WrongTries.CountAsync(context, accountId, now, cancellationToken);
            return null;
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var used = await context.Accounts
            .Where(a => a.Id == accountId
                && a.PasswordHash == checkedHash
                && a.TwoFactorEnabled
                && a.AuthenticatorSecret == storedSecret
                && (a.LockoutEnd == null || a.LockoutEnd <= now)
                && (a.AuthenticatorLastStep == null || a.AuthenticatorLastStep < step))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(a => a.AuthenticatorLastStep, step)
                    .SetProperty(a => a.AccessFailedCount, 0),
                cancellationToken);
        if (used == 0)
        {
            return null;
        }

        var session = await sessions.StartAsync(accountId, enrolOnly: false, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return session;
    }

    // The recovery code's row is deleted, the count set back to zero and the session started
    // at once. The delete takes the row's lock, so of two sign-ins with the same recovery code
    // at the same instant only one deletes it.
    private async Task<StartedSession?> SignInWithRecoveryCodeAsync(
        long accountId, string checkedHash, SensitiveValue recoveryCode, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var hash = RecoveryCodes.Hash(recoveryCode);
        await using (var transaction = await context.Database.BeginTransactionAsync(cancellationToken))
        {
            var deleted = await context.RecoveryCodes
                .Where(c => c.AccountId == accountId && c.CodeHash == hash)
                .ExecuteDeleteAsync(cancellationToken);
            if (deleted == 1)
            {
                // A lock begun, or a password changed, since the account was read rolls the
                // delete back, so the code still works after the lock or with the new password.
                if (!await ResetCountAsync(accountId, checkedHash, now, cancellationToken))
                {
                    return null;
                }

                var session = await sessions.StartAsync(accountId, enrolOnly: false, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return session;
            }
        }

        await WrongTries.CountAsync(context, accountId, now, cancellationToken);
        return null;
    }

    // The count goes back to zero, unless a lock began or the password changed since the
    // account was read.
    private async Task<bool> ResetCountAsync(
        long accountId, string checkedHash, DateTimeOffset now, CancellationToken cancellationToken) =>
        await context.Accounts
            .Where(a => a.Id == accountId
                && a.PasswordHash == checkedHash
                && (a.LockoutEnd == null || a.LockoutEnd <= now))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.AccessFailedCount, 0), cancellationToken) == 1;

    // A password with an end of validity, such as an Operator's one-time password, works
    // only before that end.
    private static bool HasEnded(DateTimeOffset? passwordExpiresAt, DateTimeOffset now) => passwordExpiresAt <= now;

    private bool Verify(string hash, SensitiveValue? password) =>
        hasher.VerifyHashedPassword(null!, hash, password?.Reveal() ?? string.Empty) != PasswordVerificationResult.Failed;
}
