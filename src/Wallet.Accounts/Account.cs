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
    /// The 30-second step of the last authenticator code accepted, so that a code is used
    /// only once (ADR 0010). Null until a code is accepted.
    /// </summary>
    public long? AuthenticatorLastStep { get; private set; }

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

    private static string NormalizedOrThrow(string name, string parameterName) =>
        Username.TryNormalize(name, out var normalized)
            ? normalized
            : throw new ArgumentException(
                $"A name has {Username.MinimumLength} to {Username.MaximumLength} characters, each a letter a to z, a digit or an underscore.",
                parameterName);
}
