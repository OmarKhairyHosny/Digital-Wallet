using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>
/// Sessions kept in the database (ADR 0010): started with a token given once, found by
/// that token on every request, listed and ended by their account. A session that is
/// ended is gone from the table, so it is refused on the very next request. Every time
/// comes from the app's clock, never from the database (ADR 0014).
/// </summary>
public sealed class SessionStore(AccountsDbContext context, TimeProvider clock)
{
    /// <summary>
    /// Starts a session for the account and gives its token, this once. The database keeps
    /// only the token's hash.
    /// </summary>
    /// <param name="enrolOnly">Whether the session may only finish enrolling an authenticator app.</param>
    /// <exception cref="InvalidOperationException">
    /// There is no account with that ID, or it has been removed. The database refuses a
    /// session for a removed account too, even one removed during this call.
    /// </exception>
    public async Task<StartedSession> StartAsync(long accountId, bool enrolOnly, CancellationToken cancellationToken)
    {
        var accounts = await context.Accounts
            .Where(a => a.Id == accountId)
            .Select(a => new { a.Kind, a.RemovedAt })
            .ToListAsync(cancellationToken);
        if (accounts.Count == 0)
        {
            throw new InvalidOperationException($"There is no account {accountId}.");
        }

        if (accounts[0].RemovedAt is not null)
        {
            throw new InvalidOperationException($"Account {accountId} has been removed and starts no session.");
        }

        var token = SessionToken.Create();
        var session = Session.Start(
            accountId, SessionToken.Hash(token), enrolOnly, SessionLimits.For(accounts[0].Kind, enrolOnly), clock.GetUtcNow());
        context.Sessions.Add(session);
        await context.SaveChangesAsync(cancellationToken);
        context.Entry(session).State = EntityState.Detached;

        return new StartedSession(session.Id, token);
    }

    /// <summary>
    /// The session of a token, and its account. Finding it counts as use, so its time
    /// without use starts again, never past its total time.
    /// </summary>
    /// <returns>Null when the token is unknown, or its session has ended or expired.</returns>
    public async Task<SessionOwner?> FindAsync(SensitiveValue token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        var hash = SessionToken.Hash(token);
        var now = clock.GetUtcNow();

        var found = await context.Sessions
            .AsNoTracking()
            .Where(s => s.TokenHash == hash && now < s.IdleEndsAt && now < s.EndsAt)
            .Join(
                context.Accounts,
                s => s.AccountId,
                a => a.Id,
                (s, a) => new { s.Id, s.AccountId, a.Kind, s.EnrolOnly, s.EndsAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return null;
        }

        var limits = SessionLimits.For(found.Kind, found.EnrolOnly);
        var idleEndsAt = Session.Earlier(now + limits.WithoutUse, found.EndsAt);

        // The same conditions again, so a session ended or expired since the read above is
        // not brought back to life: then no row changes and the token gives nothing.
        var used = await context.Sessions
            .Where(s => s.Id == found.Id && now < s.IdleEndsAt && now < s.EndsAt)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(s => s.LastUsedAt, now)
                    .SetProperty(s => s.IdleEndsAt, idleEndsAt),
                cancellationToken);

        return used == 1 ? new SessionOwner(found.Id, found.AccountId, found.Kind, found.EnrolOnly) : null;
    }

    /// <summary>The account's live sessions, oldest first, without any token or hash.</summary>
    public async Task<IReadOnlyList<LiveSession>> ListLiveAsync(long accountId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var sessions = await context.Sessions
            .AsNoTracking()
            .Where(s => s.AccountId == accountId && now < s.IdleEndsAt && now < s.EndsAt)
            .OrderBy(s => s.StartedAt)
            .ThenBy(s => s.Id)
            .Select(s => new { s.Id, s.EnrolOnly, s.StartedAt, s.LastUsedAt, s.IdleEndsAt, s.EndsAt })
            .ToListAsync(cancellationToken);

        return sessions
            .Select(s => new LiveSession(s.Id, s.EnrolOnly, s.StartedAt, s.LastUsedAt, Session.Earlier(s.IdleEndsAt, s.EndsAt)))
            .ToList();
    }

    /// <summary>
    /// Ends one session of the account. A session of another account is left as it is.
    /// </summary>
    /// <returns>Whether a session was ended.</returns>
    public async Task<bool> EndAsync(long accountId, long sessionId, CancellationToken cancellationToken) =>
        await context.Sessions
            .Where(s => s.AccountId == accountId && s.Id == sessionId)
            .ExecuteDeleteAsync(cancellationToken) > 0;

    /// <summary>Ends every session of the account.</summary>
    /// <returns>How many sessions were ended.</returns>
    public Task<int> EndAllAsync(long accountId, CancellationToken cancellationToken) =>
        context.Sessions
            .Where(s => s.AccountId == accountId)
            .ExecuteDeleteAsync(cancellationToken);

    /// <summary>
    /// Ends every enrol-only session of the account, such as when enrolment is finished.
    /// </summary>
    /// <returns>How many sessions were ended.</returns>
    public Task<int> EndEnrolOnlyAsync(long accountId, CancellationToken cancellationToken) =>
        context.Sessions
            .Where(s => s.AccountId == accountId && s.EnrolOnly)
            .ExecuteDeleteAsync(cancellationToken);

    /// <summary>
    /// Ends every session of the account except <paramref name="keptSessionId"/>, such as the
    /// one the request came with.
    /// </summary>
    /// <returns>How many sessions were ended.</returns>
    public Task<int> EndAllExceptAsync(long accountId, long keptSessionId, CancellationToken cancellationToken) =>
        context.Sessions
            .Where(s => s.AccountId == accountId && s.Id != keptSessionId)
            .ExecuteDeleteAsync(cancellationToken);
}
