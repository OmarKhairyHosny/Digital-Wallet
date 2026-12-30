namespace Wallet.Accounts;

/// <summary>
/// What <see cref="OperatorAccounts.CreateAsync"/> did. When <see cref="Refusal"/> is set,
/// nothing changed. Otherwise <see cref="Password"/> is given here once and never again:
/// the database keeps only its hash.
/// </summary>
public sealed record OperatorCreation(
    string? Name,
    SensitiveValue? Password,
    DateTimeOffset? ExpiresAt,
    bool ReplacedEarlierPassword,
    int SessionsEnded,
    string? Refusal)
{
    internal static OperatorCreation Refused(string refusal) => new(null, null, null, false, 0, refusal);
}

/// <summary>What <see cref="OperatorAccounts.RemoveAsync"/> did. When <see cref="Refusal"/> is set, nothing changed.</summary>
public sealed record OperatorRemoval(string? Name, int SessionsEnded, string? Refusal)
{
    internal static OperatorRemoval Refused(string refusal) => new(null, 0, refusal);
}
