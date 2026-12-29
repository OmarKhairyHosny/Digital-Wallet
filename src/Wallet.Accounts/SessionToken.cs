using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Wallet.Accounts;

/// <summary>
/// A session token (ADR 0010): 32 bytes from the cryptographic random generator, written as
/// base64url text without padding, which is safe in an <c>Authorization: Bearer</c> header.
/// The database keeps only its SHA-256 hash.
/// </summary>
public static class SessionToken
{
    /// <summary>How many random bytes a token has.</summary>
    public const int ByteLength = 32;

    /// <summary>How many bytes a token's hash has: SHA-256.</summary>
    public const int HashLength = 32;

    /// <summary>A new token, wrapped so that it prints as <c>[redacted]</c> (ADR 0017).</summary>
    public static SensitiveValue Create() =>
        new(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(ByteLength)));

    /// <summary>The SHA-256 hash of the token's text, as the database keeps it.</summary>
    public static byte[] Hash(SensitiveValue token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return SHA256.HashData(Encoding.UTF8.GetBytes(token.Reveal()));
    }
}
