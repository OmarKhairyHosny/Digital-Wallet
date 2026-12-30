using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Wallet.Accounts;

/// <summary>
/// The codes an authenticator app shows (ADR 0010), as ASP.NET Core Identity ships them:
/// RFC 6238 with HMAC-SHA1, 6 digits every 30 seconds, from a 20-byte secret written in
/// Base32. A code is accepted from two steps before to two steps after the current one, as
/// Identity does. The time comes from the app's clock (ADR 0014), never the system's.
/// </summary>
public static class AuthenticatorCode
{
    /// <summary>How many digits a code has.</summary>
    public const int Digits = 6;

    /// <summary>How many random bytes a secret has.</summary>
    public const int SecretByteLength = 20;

    /// <summary>How many steps before and after the current one a code is still accepted.</summary>
    public const int StepsEitherSide = 2;

    /// <summary>How long one code is shown.</summary>
    public static readonly TimeSpan Step = TimeSpan.FromSeconds(30);

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>A new secret, in Base32 as an authenticator app reads it.</summary>
    public static SensitiveValue CreateSecret() => new(ToBase32(RandomNumberGenerator.GetBytes(SecretByteLength)));

    /// <summary>The number of the 30-second step <paramref name="at"/> falls in.</summary>
    public static long StepAt(DateTimeOffset at) => at.ToUnixTimeSeconds() / (long)Step.TotalSeconds;

    /// <summary>The code of <paramref name="secret"/> for step <paramref name="step"/>.</summary>
    public static string Compute(SensitiveValue secret, long step)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return Compute(FromBase32(secret.Reveal()), step);
    }

    /// <summary>
    /// The step whose code is <paramref name="code"/>, if it is within the accepted steps
    /// around <paramref name="now"/> and later than <paramref name="lastUsedStep"/>, so a code
    /// that was used once is not accepted again. Spaces and hyphens in the code are ignored.
    /// </summary>
    public static bool TryMatch(SensitiveValue secret, SensitiveValue? code, DateTimeOffset now, long? lastUsedStep, out long step)
    {
        ArgumentNullException.ThrowIfNull(secret);
        step = 0;
        var given = code?.Reveal().Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        if (given is not { Length: Digits } || !given.All(char.IsAsciiDigit))
        {
            return false;
        }

        var key = FromBase32(secret.Reveal());
        var current = StepAt(now);
        var matched = false;
        for (var candidate = current - StepsEitherSide; candidate <= current + StepsEitherSide; candidate++)
        {
            // Every step is computed and compared in fixed time, so the answer's timing
            // says nothing of which step matched.
            var isMatch = CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(Compute(key, candidate)),
                System.Text.Encoding.ASCII.GetBytes(given));
            if (isMatch && !matched && (lastUsedStep is null || candidate > lastUsedStep))
            {
                matched = true;
                step = candidate;
            }
        }

        return matched;
    }

    private static string Compute(byte[] key, long step)
    {
        Span<byte> counter = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];
        HMACSHA1.HashData(key, counter, hash);

        // RFC 4226 dynamic truncation.
        var offset = hash[^1] & 0x0F;
        var binary = BinaryPrimitives.ReadInt32BigEndian(hash[offset..]) & 0x7FFFFFFF;
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Bytes as Base32 text without padding (RFC 4648).</summary>
    public static string ToBase32(ReadOnlySpan<byte> bytes)
    {
        var text = new System.Text.StringBuilder((bytes.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Base32Alphabet[(buffer >> (bits - 5)) & 0x1F]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            text.Append(Base32Alphabet[(buffer << (5 - bits)) & 0x1F]);
        }

        return text.ToString();
    }

    /// <summary>The bytes of Base32 text, with or without padding, in any capitals.</summary>
    /// <exception cref="FormatException">The text is not Base32.</exception>
    public static byte[] FromBase32(string text)
    {
        var bytes = new List<byte>(text.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (var c in text.TrimEnd('='))
        {
            var value = Base32Alphabet.IndexOf(char.ToUpperInvariant(c), StringComparison.Ordinal);
            if (value < 0)
            {
                throw new FormatException("A secret is written in Base32.");
            }

            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }

        return [.. bytes];
    }
}
