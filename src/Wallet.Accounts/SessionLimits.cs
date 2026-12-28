namespace Wallet.Accounts;

/// <summary>
/// How long a session lasts (ADR 0010 and "Decisions for M2" on #1). They are named
/// constants, not settings. A session ends at the first limit it reaches: the time without
/// use, which each use moves, or the total time, which never moves.
/// </summary>
public sealed record SessionLimits(TimeSpan WithoutUse, TimeSpan Total)
{
    /// <summary>A Holder session: 30 minutes without use, or 12 hours in total.</summary>
    public static readonly SessionLimits Holder = new(TimeSpan.FromMinutes(30), TimeSpan.FromHours(12));

    /// <summary>An Operator session: 15 minutes without use, or 8 hours in total.</summary>
    public static readonly SessionLimits Operator = new(TimeSpan.FromMinutes(15), TimeSpan.FromHours(8));

    /// <summary>
    /// An enrol-only session, for both kinds: 15 minutes after it started, used or not.
    /// Use cannot move it, since the time without use never passes the total time.
    /// </summary>
    public static readonly SessionLimits EnrolOnly = new(TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15));

    /// <summary>The limits for a session of an account of <paramref name="kind"/>.</summary>
    public static SessionLimits For(AccountKind kind, bool enrolOnly) => enrolOnly
        ? EnrolOnly
        : kind switch
        {
            AccountKind.Holder => Holder,
            AccountKind.Operator => Operator,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "An account is a Holder or an Operator."),
        };
}
