using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Wallet.Accounts;

/// <summary>Why a sign-up was Rejected (ADR 0012). Each has its own reason code in the API.</summary>
public enum SignUpRejection
{
    UsernameInvalid,
    DisplayNameInvalid,
    PasswordInvalid,
    UsernameTaken,
}

/// <summary>What a sign-up came to: the new Holder, or the one rule it broke.</summary>
public sealed record SignUpResult(Account? Holder, SignUpRejection? Rejection)
{
    public static SignUpResult Created(Account holder) => new(holder, null);

    public static SignUpResult Rejected(SignUpRejection rejection) => new(null, rejection);
}

/// <summary>
/// A person signs up and becomes a Holder (BRD 3.1). The rules are checked in a fixed order:
/// the Username, the Display Name, the password, then whether the Username is taken. A
/// sign-up that breaks one creates nothing. Identity hashes the password (ADR 0010); the
/// account store's unique index settles two sign-ups for the same name at the same instant.
/// </summary>
public sealed class HolderSignUp(UserManager<Account> accounts, TimeProvider clock)
{
    private const string UniqueUsernameIndex = "ux_account_user_name";

    public async Task<SignUpResult> SignUpAsync(string? username, string? displayName, SensitiveValue? password)
    {
        if (!Username.TryNormalize(username, out _))
        {
            return SignUpResult.Rejected(SignUpRejection.UsernameInvalid);
        }

        if (!DisplayName.IsValid(displayName))
        {
            return SignUpResult.Rejected(SignUpRejection.DisplayNameInvalid);
        }

        if (!Password.IsValid(password))
        {
            return SignUpResult.Rejected(SignUpRejection.PasswordInvalid);
        }

        var holder = Account.CreateHolder(username!, displayName!, clock);
        IdentityResult result;
        try
        {
            // Identity checks the password, then whether the name is taken, then stores the
            // account with the password's hash.
            result = await accounts.CreateAsync(holder, password!.Reveal());
        }
        catch (DbUpdateException error) when (
            error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } unique
            && unique.ConstraintName == UniqueUsernameIndex)
        {
            // Another sign-up stored the same name between Identity's check and this insert.
            return SignUpResult.Rejected(SignUpRejection.UsernameTaken);
        }

        if (result.Succeeded)
        {
            return SignUpResult.Created(holder);
        }

        if (result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.DuplicateUserName)))
        {
            return SignUpResult.Rejected(SignUpRejection.UsernameTaken);
        }

        if (result.Errors.Any(e => e.Code.StartsWith("Password", StringComparison.Ordinal)))
        {
            return SignUpResult.Rejected(SignUpRejection.PasswordInvalid);
        }

        throw new InvalidOperationException(
            $"Identity refused a sign-up the rules allow: {string.Join(", ", result.Errors.Select(e => e.Code))}.");
    }
}
