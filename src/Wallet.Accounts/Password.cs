namespace Wallet.Accounts;

/// <summary>
/// The rule for a password (decision 11): 12 to 128 characters, with no required character
/// types. ASP.NET Core Identity hashes it; the password itself is never stored (ADR 0010).
/// </summary>
public static class Password
{
    public const int MinimumLength = 12;

    public const int MaximumLength = 128;

    /// <summary>
    /// Whether the password may be used. Characters are counted as Unicode code points, as
    /// <see cref="DisplayName"/> counts them, so an emoji is one character.
    /// </summary>
    public static bool IsValid(SensitiveValue? candidate)
    {
        if (candidate is null)
        {
            return false;
        }

        var length = candidate.Reveal().EnumerateRunes().Count();
        return length is >= MinimumLength and <= MaximumLength;
    }
}
