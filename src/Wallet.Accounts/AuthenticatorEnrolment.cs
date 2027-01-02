using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>How a step of enrolment ended.</summary>
public enum EnrolmentOutcome
{
    /// <summary>The step was done.</summary>
    Done,

    /// <summary>The code was wrong, or the account is locked: nothing else changed.</summary>
    WrongCode,

    /// <summary>The account has already enrolled an authenticator app.</summary>
    AlreadyEnrolled,

    /// <summary>
    /// The account must change its password first: an Operator who still has the one-time
    /// password. Nothing changed.
    /// </summary>
    PasswordChangeRequired,
}

/// <summary>A started enrolment: the new secret, and the URI an authenticator app reads it from.</summary>
public sealed record StartedEnrolment(EnrolmentOutcome Outcome, SensitiveValue? Secret, SensitiveValue? OtpauthUri);

/// <summary>A confirmed enrolment: the recovery codes, given this once.</summary>
public sealed record ConfirmedEnrolment(EnrolmentOutcome Outcome, IReadOnlyList<SensitiveValue> RecoveryCodes);

/// <summary>
/// A Holder or an Operator enrols an authenticator app (BRD 3.1, ADR 0010); both kinds share
/// this one enrolment (ADR 0011). An Operator who still has the one-time password sets a
/// password first, and until then is refused. Starting gives a new secret,
/// which replaces any earlier one not yet confirmed; it is stored encrypted. Confirming with
/// a right code finishes enrolment, marks that code used, stores the hashes of 10 new
/// recovery codes and ends the account's enrol-only sessions, all at once. A wrong code
/// counts towards the sign-in lock; while the lock lasts a right code is refused too.
/// Times come from the app's clock (ADR 0014).
/// </summary>
public sealed class AuthenticatorEnrolment(
    AccountsDbContext context,
    IAuthenticatorSecretProtector protector,
    SessionStore sessions,
    TimeProvider clock)
{
    /// <summary>The name an authenticator app shows for the wallet.</summary>
    public const string Issuer = "Digital Wallet";

    public async Task<StartedEnrolment> StartAsync(long accountId, CancellationToken cancellationToken)
    {
        var account = await context.Accounts
            .AsNoTracking()
            .Where(a => a.Id == accountId)
            .Select(a => new { a.UserName, a.TwoFactorEnabled, a.MustChangePassword })
            .SingleAsync(cancellationToken);
        if (account.TwoFactorEnabled)
        {
            return new StartedEnrolment(EnrolmentOutcome.AlreadyEnrolled, null, null);
        }

        if (account.MustChangePassword)
        {
            return new StartedEnrolment(EnrolmentOutcome.PasswordChangeRequired, null, null);
        }

        var secret = AuthenticatorCode.CreateSecret();
        var stored = protector.Protect(secret);

        // Only while enrolment is not finished, so a confirmation at the same instant wins.
        var changed = await context.Accounts
            .Where(a => a.Id == accountId && !a.TwoFactorEnabled && !a.MustChangePassword)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.AuthenticatorSecret, stored), cancellationToken);
        if (changed == 0)
        {
            return new StartedEnrolment(EnrolmentOutcome.AlreadyEnrolled, null, null);
        }

        return new StartedEnrolment(EnrolmentOutcome.Done, secret, new SensitiveValue(OtpauthUri(account.UserName!, secret)));
    }

    public async Task<ConfirmedEnrolment> ConfirmAsync(long accountId, SensitiveValue? code, CancellationToken cancellationToken)
    {
        var account = await context.Accounts
            .AsNoTracking()
            .Where(a => a.Id == accountId)
            .Select(a => new { a.TwoFactorEnabled, a.MustChangePassword, a.AuthenticatorSecret, a.AuthenticatorLastStep, a.LockoutEnd })
            .SingleAsync(cancellationToken);
        if (account.TwoFactorEnabled)
        {
            return new ConfirmedEnrolment(EnrolmentOutcome.AlreadyEnrolled, []);
        }

        if (account.MustChangePassword)
        {
            return new ConfirmedEnrolment(EnrolmentOutcome.PasswordChangeRequired, []);
        }

        var now = clock.GetUtcNow();
        if (WrongTries.IsLocked(account.LockoutEnd, now))
        {
            return new ConfirmedEnrolment(EnrolmentOutcome.WrongCode, []);
        }

        long step = 0;
        var isRight = account.AuthenticatorSecret is { } stored
            && AuthenticatorCode.TryMatch(protector.Unprotect(stored), code, now, account.AuthenticatorLastStep, out step);
        if (!isRight)
        {
            await WrongTries.CountAsync(context, accountId, now, cancellationToken);
            return new ConfirmedEnrolment(EnrolmentOutcome.WrongCode, []);
        }

        var recoveryCodes = RecoveryCodes.Create();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        // The same conditions as read above, so a secret replaced, a lock begun or an
        // enrolment finished since then leaves everything as it is. The code counts as used.
        var finished = await context.Accounts
            .Where(a => a.Id == accountId
                && !a.TwoFactorEnabled
                && !a.MustChangePassword
                && a.AuthenticatorSecret == account.AuthenticatorSecret
                && (a.LockoutEnd == null || a.LockoutEnd <= now)
                && (a.AuthenticatorLastStep == null || a.AuthenticatorLastStep < step))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(a => a.TwoFactorEnabled, true)
                    .SetProperty(a => a.AuthenticatorLastStep, step)
                    .SetProperty(a => a.AccessFailedCount, 0),
                cancellationToken);
        if (finished == 0)
        {
            return new ConfirmedEnrolment(EnrolmentOutcome.WrongCode, []);
        }

        context.RecoveryCodes.AddRange(recoveryCodes.Select(c => RecoveryCode.For(accountId, c, now)));
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();

        // The person signs in again, now with the app.
        await sessions.EndEnrolOnlyAsync(accountId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ConfirmedEnrolment(EnrolmentOutcome.Done, recoveryCodes);
    }

    // The key URI format authenticator apps read, as ASP.NET Core Identity writes it. A
    // change of app (AuthenticatorChange) gives the same.
    internal static string OtpauthUri(string username, SensitiveValue secret)
    {
        var issuer = Uri.EscapeDataString(Issuer);
        var uri = new StringBuilder("otpauth://totp/")
            .Append(issuer).Append(':').Append(Uri.EscapeDataString(username))
            .Append("?secret=").Append(secret.Reveal())
            .Append("&issuer=").Append(issuer)
            .Append("&digits=").Append(AuthenticatorCode.Digits);
        return uri.ToString();
    }
}
