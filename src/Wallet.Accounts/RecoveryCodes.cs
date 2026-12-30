using System.Security.Cryptography;
using System.Text;

namespace Wallet.Accounts;

/// <summary>
/// One-time recovery codes (ADR 0010), in the form ASP.NET Core Identity ships them: five
/// characters, a hyphen, five characters, from an alphabet without look-alikes. They are
/// given to the Holder once; the database keeps only their SHA-256 hashes.
/// </summary>
public static class RecoveryCodes
{
    /// <summary>How many codes an enrolment gives.</summary>
    public const int Count = 10;

    /// <summary>How many bytes a code's hash has: SHA-256.</summary>
    public const int HashLength = 32;

    private const string Alphabet = "23456789BCDFGHJKMNPQRTVWXY";

    /// <summary><see cref="Count"/> new codes, all different.</summary>
    public static IReadOnlyList<SensitiveValue> Create()
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        while (codes.Count < Count)
        {
            var half = RandomNumberGenerator.GetString(Alphabet, 10);
            codes.Add($"{half[..5]}-{half[5..]}");
        }

        return codes.Select(code => new SensitiveValue(code)).ToList();
    }

    /// <summary>The SHA-256 hash of the code, in capitals, as the database keeps it.</summary>
    public static byte[] Hash(SensitiveValue code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return SHA256.HashData(Encoding.UTF8.GetBytes(code.Reveal().Trim().ToUpperInvariant()));
    }
}
