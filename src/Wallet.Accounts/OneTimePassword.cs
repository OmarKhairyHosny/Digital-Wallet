using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;

namespace Wallet.Accounts;

/// <summary>
/// An Operator's one-time password ("Decisions for M2" on #1): made like a session token,
/// 32 bytes from the cryptographic random generator written as base64url text. It is valid
/// for 24 hours and must be changed at the first sign-in. The database keeps only the hash
/// that Identity's password hasher makes of it.
/// </summary>
public static class OneTimePassword
{
    /// <summary>How many random bytes a one-time password has.</summary>
    public const int ByteLength = 32;

    /// <summary>How long a one-time password stays valid after it is made.</summary>
    public static readonly TimeSpan Validity = TimeSpan.FromHours(24);

    private static readonly PasswordHasher<Account> Hasher = new();

    /// <summary>A new one-time password, wrapped so that it prints as <c>[redacted]</c> (ADR 0017).</summary>
    public static SensitiveValue Create() =>
        new(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(ByteLength)));

    /// <summary>The hash Identity's password hasher makes of the password, as the database keeps it.</summary>
    public static string Hash(Account account, SensitiveValue password)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(password);
        return Hasher.HashPassword(account, password.Reveal());
    }

    /// <summary>
    /// Whether <paramref name="password"/> matches the account's stored hash. It says nothing
    /// about whether the password is still valid or the account removed.
    /// </summary>
    public static bool Matches(Account account, SensitiveValue password)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(password);
        return account.PasswordHash is { } hash &&
            Hasher.VerifyHashedPassword(account, hash, password.Reveal()) != PasswordVerificationResult.Failed;
    }
}
