namespace Wallet.Database;

/// <summary>
/// A row in the table the compatibility tests exercise. It holds no wallet data.
/// It exists so the checks that the driver and EF Core behave on the pinned
/// PostgreSQL version (ADR 0004) have real structure to run against.
/// </summary>
public sealed class CompatibilityProbe
{
    public long Id { get; private set; }

    /// <summary>Unique across rows, standing in for a Username or an idempotency key.</summary>
    public required string UniqueKey { get; init; }

    /// <summary>Any 64-bit integer, standing in for a posting amount in Halalas.</summary>
    public long SignedValue { get; init; }

    /// <summary>Kept at zero or above by a check constraint, standing in for Available.</summary>
    public long NonNegativeValue { get; init; }
}
