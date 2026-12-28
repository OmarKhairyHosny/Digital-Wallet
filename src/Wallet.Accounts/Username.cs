using System.Diagnostics.CodeAnalysis;

namespace Wallet.Accounts;

/// <summary>
/// The rule for a Holder's Username (BRD 3.1), which an Operator's sign-in name follows too
/// (ADR 0011). It needs no database; the migration holds the same rule as a check constraint.
/// </summary>
public static class Username
{
    public const int MinimumLength = 3;

    public const int MaximumLength = 20;

    /// <summary>
    /// Changes <c>A</c> to <c>Z</c> to lowercase, then accepts the name only when it has
    /// 3 to 20 characters, each an English letter <c>a</c> to <c>z</c>, a digit or an underscore.
    /// So <c>Omar_1</c> and <c>omar_1</c> are the same Username.
    /// </summary>
    /// <param name="candidate">The name as typed.</param>
    /// <param name="username">The name as stored, in lowercase, when it is accepted.</param>
    public static bool TryNormalize(string? candidate, [NotNullWhen(true)] out string? username)
    {
        username = null;
        if (candidate is null || candidate.Length is < MinimumLength or > MaximumLength)
        {
            return false;
        }

        // Only A to Z are lowered, never by culture: ToLowerInvariant would turn the
        // Kelvin sign (U+212A) into a plain "k" and let it through.
        var lowered = new char[candidate.Length];
        for (var i = 0; i < candidate.Length; i++)
        {
            var c = candidate[i];
            if (c is >= 'A' and <= 'Z')
            {
                c = (char)(c + ('a' - 'A'));
            }

            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            {
                return false;
            }

            lowered[i] = c;
        }

        username = new string(lowered);
        return true;
    }
}
