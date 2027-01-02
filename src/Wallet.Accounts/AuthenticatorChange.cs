using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>How a step of changing the authenticator app ended.</summary>
public enum AuthenticatorChangeOutcome
{
    /// <summary>The step was done.</summary>
    Done,

    /// <summary>
    /// The current password, the code or the recovery code is wrong or missing, both were
    /// given, or the account is locked: nothing changed but the count of wrong tries.
    /// </summary>
    CurrentCredentialsInvalid,

    /// <summary>
    /// There is nothing to change or to confirm: the account has not enrolled an app yet, or
    /// no change of app was started. Nothing changed.
    /// </summary>
    NotStarted,
}

/// <summary>A started change of app: the new secret, and the URI an authenticator app reads it from.</summary>
public sealed record StartedAuthenticatorChange(AuthenticatorChangeOutcome Outcome, SensitiveValue? Secret, SensitiveValue? OtpauthUri);

/// <summary>A confirmed change of app: the new recovery codes, given this once.</summary>
public sealed record ConfirmedAuthenticatorChange(AuthenticatorChangeOutcome Outcome, IReadOnlyList<SensitiveValue> RecoveryCodes);

/// <summary>
/// A signed-in Holder or Operator who has enrolled replaces their authenticator app (story 30,
/// ADR 0010). Starting takes the current password and one second factor, checked and used up
/// by <see cref="CurrentCredentials"/>, so a person who lost the app can replace it with a
/// recovery code. It keeps the new app's secret beside the old one, encrypted the same way,
/// replacing any earlier change not yet confirmed; the old app and the recovery codes keep
/// working. Confirming with a right code from the new app makes it the app, marks that code
/// used, replaces every recovery code with 10 new ones and ends every other session of the
/// account, all in one transaction; the session the request came with stays. A wrong code
/// counts towards the sign-in lock; while the lock lasts a right code is refused too. Times
/// come from the app's clock (ADR 0014). First enrolment is <see cref="AuthenticatorEnrolment"/>.
/// </summary>
public sealed class AuthenticatorChange(
    AccountsDbContext context,
    IAuthenticatorSecretProtector protector,
    CurrentCredentials credentials,
    SessionStore sessions,
    TimeProvider clock)
{
    public async Task<StartedAuthenticatorChange> StartAsync(
        long accountId,
        SensitiveValue? currentPassword,
        SensitiveValue? code,
        SensitiveValue? recoveryCode,
        CancellationToken cancellationToken)
    {
        var account = await context.Accounts
            .AsNoTracking()
            .Where(a => a.Id == accountId)
            .Select(a => new { a.UserName, a.TwoFactorEnabled })
            .SingleAsync(cancellationToken);
        if (!account.TwoFactorEnabled)
        {
            return new StartedAuthenticatorChange(AuthenticatorChangeOutcome.NotStarted, null, null);
        }

        var secret = AuthenticatorCode.CreateSecret();
        var stored = protector.Protect(secret);
        var done = await credentials.ChangeWithAsync(
            accountId,
            currentPassword,
            code,
            recoveryCode,
            async (checkedHash, token) => await context.Accounts
                .Where(a => a.Id == accountId
                    && a.PasswordHash == checkedHash
                    && a.TwoFactorEnabled
                    && a.RemovedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.PendingAuthenticatorSecret, stored), token) == 1,
            cancellationToken);
        return done
            ? new StartedAuthenticatorChange(
                AuthenticatorChangeOutcome.Done, secret, new SensitiveValue(AuthenticatorEnrolment.OtpauthUri(account.UserName!, secret)))
            : new StartedAuthenticatorChange(AuthenticatorChangeOutcome.CurrentCredentialsInvalid, null, null);
    }

    /// <param name="keptSessionId">The session the request came with: the one that stays.</param>
    public async Task<ConfirmedAuthenticatorChange> ConfirmAsync(
        long accountId, long keptSessionId, SensitiveValue? code, CancellationToken cancellationToken)
    {
        var account = await context.Accounts
            .AsNoTracking()
            .Where(a => a.Id == accountId)
            .Select(a => new { a.TwoFactorEnabled, a.PendingAuthenticatorSecret, a.LockoutEnd })
            .SingleAsync(cancellationToken);
        if (!account.TwoFactorEnabled || account.PendingAuthenticatorSecret is not { } pending)
        {
            return new ConfirmedAuthenticatorChange(AuthenticatorChangeOutcome.NotStarted, []);
        }

        var now = clock.GetUtcNow();
        if (WrongTries.IsLocked(account.LockoutEnd, now))
        {
            return new ConfirmedAuthenticatorChange(AuthenticatorChangeOutcome.CurrentCredentialsInvalid, []);
        }

        // No code of the new app has been used yet, so any step around now is accepted, even
        // the step of the old app's code that started the change.
        if (!AuthenticatorCode.TryMatch(protector.Unprotect(pending), code, now, lastUsedStep: null, out var step))
        {
            await WrongTries.CountAsync(context, accountId, now, cancellationToken);
            return new ConfirmedAuthenticatorChange(AuthenticatorChangeOutcome.CurrentCredentialsInvalid, []);
        }

        var recoveryCodes = RecoveryCodes.Create();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        // The same conditions as read above, so a change started again, a lock begun or an
        // account removed since then leaves everything as it is. The code counts as used.
        var finished = await context.Accounts
            .Where(a => a.Id == accountId
                && a.TwoFactorEnabled
                && a.RemovedAt == null
                && a.PendingAuthenticatorSecret == pending
                && (a.LockoutEnd == null || a.LockoutEnd <= now))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(a => a.AuthenticatorSecret, pending)
                    .SetProperty(a => a.PendingAuthenticatorSecret, (string?)null)
                    .SetProperty(a => a.AuthenticatorLastStep, step),
                cancellationToken);
        if (finished == 0)
        {
            return new ConfirmedAuthenticatorChange(AuthenticatorChangeOutcome.CurrentCredentialsInvalid, []);
        }

        // The old recovery codes go with the old app.
        await context.RecoveryCodes.Where(c => c.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);
        context.RecoveryCodes.AddRange(recoveryCodes.Select(c => RecoveryCode.For(accountId, c, now)));
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();

        await sessions.EndAllExceptAsync(accountId, keptSessionId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ConfirmedAuthenticatorChange(AuthenticatorChangeOutcome.Done, recoveryCodes);
    }
}
