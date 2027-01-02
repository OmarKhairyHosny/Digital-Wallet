using Microsoft.AspNetCore.Identity;

namespace Wallet.Accounts;

/// <summary>
/// One account in the one account store (ADR 0011): a Holder's or an Operator's. It builds
/// on Identity's user type so later tickets can use Identity as shipped (ADR 0013).
/// <see cref="IdentityUser{TKey}.UserName"/> holds the Holder's Username or the Operator's
/// sign-in name, in lowercase. No email address or phone number is stored (BRD 3.1).
/// </summary>
public sealed class Account : IdentityUser<long>
{
    // For EF Core, which sets the properties itself when it reads a row.
    private Account()
    {
    }

    /// <summary>Holder or Operator, fixed at creation; the database refuses a change.</summary>
    public AccountKind Kind { get; private set; }

    /// <summary>The Holder's Display Name. An Operator has none.</summary>
    public string? DisplayName { get; private set; }

    /// <summary>When the account was created, by the app's clock (ADR 0014).</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// The authenticator app's secret, encrypted with Data Protection (ADR 0010), from the
    /// start of enrolment on. Null until enrolment starts. Whether enrolment is finished is
    /// <see cref="IdentityUser{TKey}.TwoFactorEnabled"/>.
    /// </summary>
    public string? AuthenticatorSecret { get; private set; }

    /// <summary>
    /// The secret of a new authenticator app while a change of app waits to be confirmed,
    /// encrypted as <see cref="AuthenticatorSecret"/> is (ADR 0010). Null when no change is
    /// waiting. Until the change is confirmed, <see cref="AuthenticatorSecret"/> is the app
    /// that works.
    /// </summary>
    public string? PendingAuthenticatorSecret { get; private set; }

    /// <summary>
    /// The 30-second step of the last authenticator code accepted, so that a code is used
    /// only once (ADR 0010). Null until a code is accepted.
    /// </summary>
    public long? AuthenticatorLastStep { get; private set; }

    /// <summary>
    /// When the password in <see cref="IdentityUser{TKey}.PasswordHash"/> stops being valid,
    /// by the app's clock. Null when it does not end, or when there is no password.
    /// </summary>
    public DateTimeOffset? PasswordExpiresAt { get; private set; }

    /// <summary>
    /// Whether the password must be changed at the next sign-in. An Operator's one-time
    /// password must be; until it is, the Operator has not finished the first sign-in.
    /// </summary>
    public bool MustChangePassword { get; private set; }

    /// <summary>
    /// When an Operator was removed, by the app's clock, or null. A removed account never
    /// signs in again and the database refuses its sessions; its row and its name stay.
    /// </summary>
    public DateTimeOffset? RemovedAt { get; private set; }

    /// <summary>Whether the account has been removed.</summary>
    public bool IsRemoved => RemovedAt is not null;

    /// <summary>
    /// Whether the account is an Operator still waiting to finish the first sign-in: it is
    /// not removed and its one-time password has not been changed yet.
    /// </summary>
    public bool IsOperatorBeforeFirstSignIn => Kind == AccountKind.Operator && !IsRemoved && MustChangePassword;

    /// <exception cref="ArgumentException">The Username or the Display Name breaks its rule.</exception>
    public static Account CreateHolder(string username, string displayName, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (!Accounts.DisplayName.IsValid(displayName))
        {
            throw new ArgumentException(
                $"A Display Name has {Accounts.DisplayName.MinimumLength} to {Accounts.DisplayName.MaximumLength} characters and no line breaks or control characters.",
                nameof(displayName));
        }

        return new Account
        {
            Kind = AccountKind.Holder,
            UserName = NormalizedOrThrow(username, nameof(username)),
            DisplayName = displayName,
            CreatedAt = clock.GetUtcNow(),
        };
    }

    /// <exception cref="ArgumentException">The sign-in name breaks the Username rule.</exception>
    public static Account CreateOperator(string signInName, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return new Account
        {
            Kind = AccountKind.Operator,
            UserName = NormalizedOrThrow(signInName, nameof(signInName)),
            CreatedAt = clock.GetUtcNow(),
        };
    }

    /// <summary>
    /// Gives the account a one-time password that ends at <paramref name="expiresAt"/> and
    /// must be changed at the next sign-in. Only its hash is kept; any password before it
    /// stops matching.
    /// </summary>
    internal void SetOneTimePassword(string passwordHash, DateTimeOffset expiresAt)
    {
        ArgumentException.ThrowIfNullOrEmpty(passwordHash);
        PasswordHash = passwordHash;
        PasswordExpiresAt = expiresAt;
        MustChangePassword = true;
    }

    /// <summary>
    /// Marks the account as removed and drops its password, so it can never sign in again.
    /// </summary>
    internal void MarkRemoved(DateTimeOffset now)
    {
        RemovedAt = now;
        PasswordHash = null;
        PasswordExpiresAt = null;
        MustChangePassword = false;
    }

    private static string NormalizedOrThrow(string name, string parameterName) =>
        Username.TryNormalize(name, out var normalized)
            ? normalized
            : throw new ArgumentException(
                $"A name has {Username.MinimumLength} to {Username.MaximumLength} characters, each a letter a to z, a digit or an underscore.",
                parameterName);
}
