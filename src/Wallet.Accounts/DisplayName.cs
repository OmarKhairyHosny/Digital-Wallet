using System.Text;

namespace Wallet.Accounts;

/// <summary>
/// The rule for a Holder's Display Name (decision 12): 1 to 50 characters with no line
/// breaks or control characters. The migration holds the same rule as a check constraint.
/// </summary>
public static class DisplayName
{
    public const int MinimumLength = 1;

    public const int MaximumLength = 50;

    /// <summary>
    /// Whether the name may be stored as it is. Characters are counted as Unicode code
    /// points, as PostgreSQL's <c>char_length</c> counts them.
    /// </summary>
    public static bool IsValid(string? candidate)
    {
        if (candidate is null)
        {
            return false;
        }

        var length = 0;
        foreach (var rune in candidate.EnumerateRunes())
        {
            if (Rune.IsControl(rune) || IsLineBreak(rune))
            {
                return false;
            }

            length++;
        }

        return length is >= MinimumLength and <= MaximumLength;
    }

    // The line breaks that are not control characters: line and paragraph separator.
    // Line feed, carriage return and next line (U+0085) are control characters already.
    private static bool IsLineBreak(Rune rune) => rune.Value is 0x2028 or 0x2029;
}
