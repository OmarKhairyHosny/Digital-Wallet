namespace Wallet.Accounts;

/// <summary>
/// A session just started. The token is given here once and never again: the database
/// keeps only its hash.
/// </summary>
public sealed record StartedSession(long SessionId, SensitiveValue Token);

/// <summary>Whose a token is: the session, its account and kind, and whether it can only enrol.</summary>
public sealed record SessionOwner(long SessionId, long AccountId, AccountKind Kind, bool EnrolOnly);

/// <summary>A live session of an account, as listed to that account. It has no token and no hash.</summary>
public sealed record LiveSession(
    long SessionId,
    bool EnrolOnly,
    DateTimeOffset StartedAt,
    DateTimeOffset LastUsedAt,
    DateTimeOffset EndsAt);
