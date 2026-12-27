namespace FundingSource.Simulator;

/// <summary>What a Funding Source request asks for: money in, or money out.</summary>
public enum FundingSourceRequestKind
{
    /// <summary>Money from the Funding Source into a Wallet; <c>"top-up"</c> on the wire.</summary>
    TopUp,

    /// <summary>Money out of a Wallet to the Funding Source; <c>"withdrawal"</c> on the wire.</summary>
    Withdrawal,
}

/// <summary>The simulator's answer to a Funding Source request (ADR 0009).</summary>
public enum FundingSourceAnswer
{
    /// <summary>The Funding Source said yes; <c>"approved"</c> on the wire. The default behaviour.</summary>
    Approved,

    /// <summary>The Funding Source said no; <c>"refused"</c> on the wire.</summary>
    Refused,

    /// <summary>The Funding Source has not answered yet; <c>"no-answer-yet"</c> on the wire.</summary>
    NoAnswerYet,
}

/// <summary>
/// One Funding Source request (ADR 0009, "One call shape"): the Movement's ID as its
/// reference, its kind and its amount in whole Halalas. It can only be made valid.
/// </summary>
public sealed record FundingSourceRequest
{
    /// <summary>The longest reference allowed.</summary>
    public const int MaxReferenceLength = 64;

    public FundingSourceRequest(string reference, FundingSourceRequestKind kind, long amount)
    {
        if (!IsValidReference(reference))
        {
            throw new ArgumentException(
                $"A reference is 1 to {MaxReferenceLength} characters of A-Z, a-z, 0-9 and '-'.", nameof(reference));
        }

        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of Funding Source request.");
        }

        if (!IsValidAmount(amount))
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "An amount is at least 1 Halala.");
        }

        Reference = reference;
        Kind = kind;
        Amount = amount;
    }

    /// <summary>The Movement's ID.</summary>
    public string Reference { get; }

    public FundingSourceRequestKind Kind { get; }

    /// <summary>The amount in whole Halalas.</summary>
    public long Amount { get; }

    public static bool IsValidReference(string? reference) =>
        reference is { Length: >= 1 and <= MaxReferenceLength } && reference.All(IsReferenceCharacter);

    public static bool IsValidAmount(long amount) => amount >= 1;

    private static bool IsReferenceCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '-';
}
