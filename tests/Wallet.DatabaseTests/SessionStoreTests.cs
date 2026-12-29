using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Wallet.Accounts;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Sessions kept in the database (ADR 0010): they end on time by the app's clock, which the
/// tests move (ADR 0014), and an ended session is refused on the very next request. Every
/// operation runs as the restricted role the running app uses (ADR 0013).
/// </summary>
public sealed class SessionStoreTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    // PostgreSQL's SQLSTATE codes, as the driver names them in PostgresErrorCodes.
    private const string CheckViolation = "23514";
    private const string InsufficientPrivilege = "42501";

    private static readonly TimeSpan JustBefore = TimeSpan.FromSeconds(1);

    private readonly MovableClock _clock = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));

    public static TheoryData<AccountKind, TimeSpan> LimitsWithoutUse => new()
    {
        { AccountKind.Holder, TimeSpan.FromMinutes(30) },
        { AccountKind.Operator, TimeSpan.FromMinutes(15) },
    };

    [Theory]
    [MemberData(nameof(LimitsWithoutUse))]
    public async Task A_session_ends_after_its_time_without_use_and_each_use_moves_that_limit(AccountKind kind, TimeSpan withoutUse)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(kind, cancellationToken);
        var started = await StartAsync(accountId, enrolOnly: false, cancellationToken);

        _clock.Advance(withoutUse - JustBefore);
        Assert.NotNull(await FindAsync(started.Token, cancellationToken));

        // Twice the limit since the start, less two seconds: found only because the use
        // above moved the limit.
        _clock.Advance(withoutUse - JustBefore);
        Assert.NotNull(await FindAsync(started.Token, cancellationToken));

        _clock.Advance(withoutUse);
        Assert.Null(await FindAsync(started.Token, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(LimitsWithoutUse))]
    public async Task A_session_not_used_ends_once_its_time_without_use_is_reached(AccountKind kind, TimeSpan withoutUse)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(kind, cancellationToken);
        var findsJustBefore = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var findsAtTheLimit = await StartAsync(accountId, enrolOnly: false, cancellationToken);

        _clock.Advance(withoutUse - JustBefore);
        Assert.NotNull(await FindAsync(findsJustBefore.Token, cancellationToken));

        _clock.Advance(JustBefore);
        Assert.Null(await FindAsync(findsAtTheLimit.Token, cancellationToken));
    }

    public static TheoryData<AccountKind, TimeSpan, TimeSpan> TotalLimits => new()
    {
        { AccountKind.Holder, TimeSpan.FromMinutes(30), TimeSpan.FromHours(12) },
        { AccountKind.Operator, TimeSpan.FromMinutes(15), TimeSpan.FromHours(8) },
    };

    [Theory]
    [MemberData(nameof(TotalLimits))]
    public async Task A_session_in_use_ends_once_its_total_time_is_reached_and_use_never_moves_it(
        AccountKind kind,
        TimeSpan withoutUse,
        TimeSpan total)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(kind, cancellationToken);
        var started = await StartAsync(accountId, enrolOnly: false, cancellationToken);

        // Used a minute before each limit without use, so only the total limit can end it.
        var step = withoutUse - TimeSpan.FromMinutes(1);
        var elapsed = TimeSpan.Zero;
        while (elapsed + step < total - JustBefore)
        {
            _clock.Advance(step);
            elapsed += step;
            Assert.NotNull(await FindAsync(started.Token, cancellationToken));
        }

        _clock.Advance(total - JustBefore - elapsed);
        Assert.NotNull(await FindAsync(started.Token, cancellationToken));

        _clock.Advance(JustBefore);
        Assert.Null(await FindAsync(started.Token, cancellationToken));
    }

    [Theory]
    [InlineData(AccountKind.Holder)]
    [InlineData(AccountKind.Operator)]
    public async Task An_enrol_only_session_ends_fifteen_minutes_after_it_started_used_or_not(AccountKind kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(kind, cancellationToken);
        var used = await StartAsync(accountId, enrolOnly: true, cancellationToken);
        var notUsed = await StartAsync(accountId, enrolOnly: true, cancellationToken);
        var unusedAtTheLimit = await StartAsync(accountId, enrolOnly: true, cancellationToken);

        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.NotNull(await FindAsync(used.Token, cancellationToken));
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.NotNull(await FindAsync(used.Token, cancellationToken));

        _clock.Advance(TimeSpan.FromMinutes(5) - JustBefore);
        Assert.NotNull(await FindAsync(used.Token, cancellationToken));
        Assert.NotNull(await FindAsync(notUsed.Token, cancellationToken));

        _clock.Advance(JustBefore);
        Assert.Null(await FindAsync(used.Token, cancellationToken));
        Assert.Null(await FindAsync(notUsed.Token, cancellationToken));
        Assert.Null(await FindAsync(unusedAtTheLimit.Token, cancellationToken));
    }

    [Theory]
    [InlineData(AccountKind.Holder, false)]
    [InlineData(AccountKind.Holder, true)]
    [InlineData(AccountKind.Operator, false)]
    [InlineData(AccountKind.Operator, true)]
    public async Task Finding_a_token_gives_its_session_account_kind_and_whether_it_can_only_enrol(AccountKind kind, bool enrolOnly)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(kind, cancellationToken);
        var started = await StartAsync(accountId, enrolOnly, cancellationToken);

        var owner = await FindAsync(started.Token, cancellationToken);

        Assert.Equal(new SessionOwner(started.SessionId, accountId, kind, enrolOnly), owner);
    }

    [Fact]
    public async Task An_unknown_token_gives_nothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        await StartAsync(accountId, enrolOnly: false, cancellationToken);

        Assert.Null(await FindAsync(SessionToken.Create(), cancellationToken));
        Assert.Null(await FindAsync(new SensitiveValue(""), cancellationToken));
    }

    [Fact]
    public async Task Starting_a_session_for_an_account_that_does_not_exist_is_refused()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => StartAsync(long.MaxValue, enrolOnly: false, cancellationToken));
    }

    [Fact]
    public async Task Each_session_has_its_own_token()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);

        var first = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var second = await StartAsync(accountId, enrolOnly: false, cancellationToken);

        Assert.NotEqual(first.SessionId, second.SessionId);
        Assert.NotEqual(first.Token.Reveal(), second.Token.Reveal());
        Assert.Equal(first.SessionId, (await FindAsync(first.Token, cancellationToken))!.SessionId);
        Assert.Equal(second.SessionId, (await FindAsync(second.Token, cancellationToken))!.SessionId);
    }

    [Fact]
    public async Task The_stored_row_holds_the_hash_of_the_token_and_not_the_token()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var started = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var token = started.Token.Reveal();

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var hash = await ScalarAsync<byte[]>(
            connection, "SELECT token_hash FROM session WHERE id = @id", cancellationToken, ("id", started.SessionId));
        var row = await ScalarAsync<string>(
            connection, "SELECT row_to_json(s)::text FROM session s WHERE id = @id", cancellationToken, ("id", started.SessionId));

        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token)), hash);
        Assert.DoesNotContain(token, row, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToHexString(RawBytesOf(token)), row, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_times_come_from_the_app_s_clock()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var startedAt = _clock.GetUtcNow();
        var started = await StartAsync(accountId, enrolOnly: false, cancellationToken);

        _clock.Advance(TimeSpan.FromMinutes(10));
        await FindAsync(started.Token, cancellationToken);

        var listed = Assert.Single(await ListAsync(accountId, cancellationToken));
        Assert.Equal(started.SessionId, listed.SessionId);
        Assert.False(listed.EnrolOnly);
        Assert.Equal(startedAt, listed.StartedAt);
        Assert.Equal(startedAt + TimeSpan.FromMinutes(10), listed.LastUsedAt);
        Assert.Equal(startedAt + TimeSpan.FromMinutes(40), listed.EndsAt);
    }

    [Fact]
    public async Task Listing_gives_only_the_account_s_live_sessions_without_any_token_or_hash()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var otherAccountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var expires = await StartAsync(accountId, enrolOnly: true, cancellationToken);
        var ended = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var live = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        await StartAsync(otherAccountId, enrolOnly: false, cancellationToken);
        await EndAsync(accountId, ended.SessionId, cancellationToken);

        _clock.Advance(TimeSpan.FromMinutes(15));

        var listed = Assert.Single(await ListAsync(accountId, cancellationToken));
        Assert.Equal(live.SessionId, listed.SessionId);
        Assert.NotEqual(expires.SessionId, listed.SessionId);
        Assert.DoesNotContain(
            typeof(LiveSession).GetProperties(),
            property => property.PropertyType == typeof(SensitiveValue)
                || property.PropertyType == typeof(byte[])
                || property.Name.Contains("Token", StringComparison.Ordinal)
                || property.Name.Contains("Hash", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ending_one_session_ends_that_one_on_the_very_next_request_and_no_other()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var otherAccountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var ended = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var kept = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var others = await StartAsync(otherAccountId, enrolOnly: false, cancellationToken);
        Assert.NotNull(await FindAsync(ended.Token, cancellationToken));

        Assert.True(await EndAsync(accountId, ended.SessionId, cancellationToken));

        Assert.Null(await FindAsync(ended.Token, cancellationToken));
        Assert.NotNull(await FindAsync(kept.Token, cancellationToken));
        Assert.NotNull(await FindAsync(others.Token, cancellationToken));
        Assert.False(await EndAsync(accountId, ended.SessionId, cancellationToken));
    }

    [Fact]
    public async Task Ending_a_session_by_its_ID_does_nothing_when_it_belongs_to_another_account()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var otherAccountId = await CreateAccountAsync(AccountKind.Operator, cancellationToken);
        var own = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var others = await StartAsync(otherAccountId, enrolOnly: false, cancellationToken);

        Assert.False(await EndAsync(accountId, others.SessionId, cancellationToken));

        Assert.NotNull(await FindAsync(others.Token, cancellationToken));
        Assert.NotNull(await FindAsync(own.Token, cancellationToken));
        Assert.Single(await ListAsync(otherAccountId, cancellationToken));
    }

    [Fact]
    public async Task Ending_all_sessions_ends_every_one_of_the_account_and_no_other_account_s()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var otherAccountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var first = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var second = await StartAsync(accountId, enrolOnly: true, cancellationToken);
        var others = await StartAsync(otherAccountId, enrolOnly: false, cancellationToken);

        Assert.Equal(2, await EndAllAsync(accountId, cancellationToken));

        Assert.Null(await FindAsync(first.Token, cancellationToken));
        Assert.Null(await FindAsync(second.Token, cancellationToken));
        Assert.Empty(await ListAsync(accountId, cancellationToken));
        Assert.NotNull(await FindAsync(others.Token, cancellationToken));
    }

    [Fact]
    public async Task Ending_all_but_one_keeps_only_that_one_and_no_other_account_s_is_touched()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Operator, cancellationToken);
        var otherAccountId = await CreateAccountAsync(AccountKind.Operator, cancellationToken);
        var first = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var kept = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var third = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var others = await StartAsync(otherAccountId, enrolOnly: false, cancellationToken);

        Assert.Equal(2, await EndAllExceptAsync(accountId, kept.SessionId, cancellationToken));

        Assert.Null(await FindAsync(first.Token, cancellationToken));
        Assert.Null(await FindAsync(third.Token, cancellationToken));
        Assert.NotNull(await FindAsync(kept.Token, cancellationToken));
        Assert.NotNull(await FindAsync(others.Token, cancellationToken));
        Assert.Equal(kept.SessionId, Assert.Single(await ListAsync(accountId, cancellationToken)).SessionId);
    }

    [Fact]
    public async Task Ending_all_but_another_account_s_session_still_ends_every_one_of_the_account()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var otherAccountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var own = await StartAsync(accountId, enrolOnly: false, cancellationToken);
        var others = await StartAsync(otherAccountId, enrolOnly: false, cancellationToken);

        Assert.Equal(1, await EndAllExceptAsync(accountId, others.SessionId, cancellationToken));

        Assert.Null(await FindAsync(own.Token, cancellationToken));
        Assert.NotNull(await FindAsync(others.Token, cancellationToken));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    public async Task A_hash_that_is_not_32_bytes_is_refused(int length)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var now = _clock.GetUtcNow();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(
            connection, accountId, new byte[length], now, now + TimeSpan.FromMinutes(30), now + TimeSpan.FromHours(12), cancellationToken));

        Assert.Equal(CheckViolation, error.SqlState);
        Assert.Equal("ck_session_token_hash", error.ConstraintName);
    }

    [Fact]
    public async Task A_time_without_use_past_the_total_time_is_refused()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accountId = await CreateAccountAsync(AccountKind.Holder, cancellationToken);
        var now = _clock.GetUtcNow();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(
            connection, accountId, new byte[32], now, now + TimeSpan.FromHours(13), now + TimeSpan.FromHours(12), cancellationToken));

        Assert.Equal(CheckViolation, error.SqlState);
        Assert.Equal("ck_session_idle_ends_at", error.ConstraintName);
    }

    public static TheoryData<string> StructureChanges => new(
        "ALTER TABLE session ADD COLUMN token text",
        "ALTER TABLE session DROP CONSTRAINT ck_session_token_hash",
        "ALTER TABLE session DROP CONSTRAINT fk_session_account",
        "DROP INDEX ux_session_token_hash",
        "CREATE INDEX ix_intruder ON session (started_at)",
        "DROP TABLE session",
        "TRUNCATE session");

    [Theory]
    [MemberData(nameof(StructureChanges))]
    public async Task The_restricted_role_cannot_change_the_session_table_s_structure(string statement)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(statement, connection);

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(cancellationToken));

        Assert.Equal(InsufficientPrivilege, error.SqlState);
    }

    private async Task<long> CreateAccountAsync(AccountKind kind, CancellationToken cancellationToken)
    {
        var name = ("s" + Guid.NewGuid().ToString("N"))[..16];
        var account = kind == AccountKind.Holder
            ? Account.CreateHolder(name, "Omar", _clock)
            : Account.CreateOperator(name, _clock);

        await using var context = database.CreateAccountsContext();
        context.Accounts.Add(account);
        await context.SaveChangesAsync(cancellationToken);
        return account.Id;
    }

    // Each call has a context of its own, as each request in the running app has.
    private async Task<T> WithStoreAsync<T>(Func<SessionStore, Task<T>> use)
    {
        await using var context = database.CreateAccountsContext();
        return await use(new SessionStore(context, _clock));
    }

    private Task<StartedSession> StartAsync(long accountId, bool enrolOnly, CancellationToken cancellationToken) =>
        WithStoreAsync(store => store.StartAsync(accountId, enrolOnly, cancellationToken));

    private Task<SessionOwner?> FindAsync(SensitiveValue token, CancellationToken cancellationToken) =>
        WithStoreAsync(store => store.FindAsync(token, cancellationToken));

    private Task<IReadOnlyList<LiveSession>> ListAsync(long accountId, CancellationToken cancellationToken) =>
        WithStoreAsync(store => store.ListLiveAsync(accountId, cancellationToken));

    private Task<bool> EndAsync(long accountId, long sessionId, CancellationToken cancellationToken) =>
        WithStoreAsync(store => store.EndAsync(accountId, sessionId, cancellationToken));

    private Task<int> EndAllAsync(long accountId, CancellationToken cancellationToken) =>
        WithStoreAsync(store => store.EndAllAsync(accountId, cancellationToken));

    private Task<int> EndAllExceptAsync(long accountId, long keptSessionId, CancellationToken cancellationToken) =>
        WithStoreAsync(store => store.EndAllExceptAsync(accountId, keptSessionId, cancellationToken));

    private static byte[] RawBytesOf(string token) => System.Buffers.Text.Base64Url.DecodeFromChars(token);

    private static async Task InsertAsync(
        NpgsqlConnection connection,
        long accountId,
        byte[] hash,
        DateTimeOffset startedAt,
        DateTimeOffset idleEndsAt,
        DateTimeOffset endsAt,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO session (account_id, token_hash, enrol_only, started_at, last_used_at, idle_ends_at, ends_at)
            VALUES (@account_id, @token_hash, false, @started_at, @started_at, @idle_ends_at, @ends_at)
            """,
            connection);
        command.Parameters.Add(new NpgsqlParameter("account_id", accountId));
        command.Parameters.Add(new NpgsqlParameter("token_hash", hash));
        command.Parameters.Add(new NpgsqlParameter("started_at", startedAt));
        command.Parameters.Add(new NpgsqlParameter("idle_ends_at", idleEndsAt));
        command.Parameters.Add(new NpgsqlParameter("ends_at", endsAt));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter(name, value));
        }

        return (T)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>The app's clock, moved by the test (ADR 0014).</summary>
    private sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
