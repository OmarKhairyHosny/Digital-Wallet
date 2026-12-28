namespace Wallet.Accounts;

/// <summary>
/// One session of an account, kept in the database so that deleting it ends access on the
/// very next request (ADR 0010). It holds the SHA-256 hash of its token, never the token.
/// Its times come from the app's clock (ADR 0014). <see cref="SessionStore"/> starts,
/// finds and ends sessions; nothing else writes one.
/// </summary>
internal sealed class Session
{
    // For EF Core, which sets the properties itself when it reads a row.
    private Session()
    {
    }

    public long Id { get; private set; }

    public long AccountId { get; private set; }

    /// <summary>The SHA-256 hash of the token, 32 bytes.</summary>
    public byte[] TokenHash { get; private set; } = [];

    /// <summary>Whether the session may only finish enrolling an authenticator app.</summary>
    public bool EnrolOnly { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset LastUsedAt { get; private set; }

    /// <summary>When the session ends without use. Each use moves it, never past <see cref="EndsAt"/>.</summary>
    public DateTimeOffset IdleEndsAt { get; private set; }

    /// <summary>When the session ends in total, used or not. It never moves.</summary>
    public DateTimeOffset EndsAt { get; private set; }

    public static Session Start(long accountId, byte[] tokenHash, bool enrolOnly, SessionLimits limits, DateTimeOffset now)
    {
        var endsAt = now + limits.Total;
        return new Session
        {
            AccountId = accountId,
            TokenHash = tokenHash,
            EnrolOnly = enrolOnly,
            StartedAt = now,
            LastUsedAt = now,
            IdleEndsAt = Earlier(now + limits.WithoutUse, endsAt),
            EndsAt = endsAt,
        };
    }

    /// <summary>Whether the session is live at <paramref name="now"/>: each limit is still ahead.</summary>
    public bool IsLiveAt(DateTimeOffset now) => now < IdleEndsAt && now < EndsAt;

    internal static DateTimeOffset Earlier(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
