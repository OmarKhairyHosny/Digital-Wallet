using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wallet.Accounts;
using Wallet.Admin;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// The <c>Wallet.Admin</c> commands that create and remove an Operator, since there is no
/// Operator sign-up (stories 32, 35 and 36). They connect with the owner role; the checks
/// read as the restricted role the running app uses (ADR 0013), on a clock the test moves
/// (ADR 0014).
/// </summary>
public sealed class OperatorCommandsTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    // Long enough that a slow machine does not fail a healthy run, and only ever
    // waited out in full when something is wrong.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly MovableClock _clock = new(Start);

    [Fact]
    public async Task Create_operator_stores_an_Operator_whose_hash_matches_the_printed_password_valid_for_24_hours()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = NewName();

        var run = await RunAsync(["create-operator", name.ToUpperInvariant()], cancellationToken);

        Assert.True(run.ExitCode == 0, $"create-operator exited with {run.ExitCode}: {run.Error}");
        var password = PasswordFrom(run.Output);
        var account = await ReadAsync(name, cancellationToken);
        Assert.Equal(AccountKind.Operator, account.Kind);
        Assert.Equal(name, account.UserName);
        Assert.Null(account.DisplayName);
        Assert.True(OneTimePassword.Matches(account, password));
        Assert.False(OneTimePassword.Matches(account, OneTimePassword.Create()));
        Assert.Equal(Start + TimeSpan.FromHours(24), account.PasswordExpiresAt);
        Assert.True(account.MustChangePassword);
        Assert.Null(account.RemovedAt);

        // The password itself is stored nowhere in the row.
        Assert.DoesNotContain(password.Reveal(), await RowTextAsync(name, cancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_operator_again_before_the_first_sign_in_replaces_the_password_and_ends_the_sessions()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = NewName();
        var first = PasswordFrom((await RunAsync(["create-operator", name], cancellationToken)).Output);
        var accountId = (await ReadAsync(name, cancellationToken)).Id;
        var session = await WithSessionsAsync(store => store.StartAsync(accountId, enrolOnly: true, cancellationToken));

        _clock.Advance(TimeSpan.FromHours(3));
        var run = await RunAsync(["create-operator", name], cancellationToken);

        Assert.True(run.ExitCode == 0, $"create-operator exited with {run.ExitCode}: {run.Error}");
        var second = PasswordFrom(run.Output);
        var account = await ReadAsync(name, cancellationToken);
        Assert.Equal(accountId, account.Id);
        Assert.False(OneTimePassword.Matches(account, first));
        Assert.True(OneTimePassword.Matches(account, second));
        Assert.Equal(Start + TimeSpan.FromHours(27), account.PasswordExpiresAt);
        Assert.True(account.MustChangePassword);
        Assert.Equal(1, await CountAsync(name, cancellationToken));
        Assert.Null(await WithSessionsAsync(store => store.FindAsync(session.Token, cancellationToken)));
    }

    public static TheoryData<string> NamesThatBreakTheRule => new() { "ab", "abcdefghijklmnopqrstu", "omar-1", "émile", "a b c" };

    [Theory]
    [MemberData(nameof(NamesThatBreakTheRule))]
    public async Task Create_operator_with_a_name_that_breaks_the_rule_exits_1_and_changes_nothing(string name)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var before = await TableTextAsync(cancellationToken);

        var run = await RunAsync(["create-operator", name], cancellationToken);

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("is not a valid name", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
        Assert.Equal(before, await TableTextAsync(cancellationToken));
    }

    [Fact]
    public async Task Create_operator_with_a_Holders_Username_exits_1_and_changes_nothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = NewName();
        await AddHolderAsync(name, cancellationToken);

        await AssertRefusedAsync(["create-operator", name], "Holder", cancellationToken);
    }

    [Fact]
    public async Task Create_operator_with_a_removed_Operators_name_exits_1_and_changes_nothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = NewName();
        await RunAsync(["create-operator", name], cancellationToken);
        Assert.Equal(0, (await RunAsync(["remove-operator", name], cancellationToken)).ExitCode);

        await AssertRefusedAsync(["create-operator", name], "removed", cancellationToken);
    }

    [Fact]
    public async Task Create_operator_for_an_Operator_who_finished_the_first_sign_in_exits_1_and_changes_nothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = NewName();
        await RunAsync(["create-operator", name], cancellationToken);
        await ExecuteAsOwnerAsync(
            "UPDATE account SET must_change_password = false, password_expires_at = NULL WHERE user_name = @name",
            name,
            cancellationToken);

        await AssertRefusedAsync(["create-operator", name], "finished the first sign-in", cancellationToken);
    }

    [Fact]
    public async Task Remove_operator_ends_the_sessions_and_no_new_one_can_start_while_the_row_and_name_stay()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = NewName();
        await RunAsync(["create-operator", name], cancellationToken);
        var accountId = (await ReadAsync(name, cancellationToken)).Id;
        var session = await WithSessionsAsync(store => store.StartAsync(accountId, enrolOnly: false, cancellationToken));
        _clock.Advance(TimeSpan.FromMinutes(1));

        var run = await RunAsync(["remove-operator", name], cancellationToken);

        Assert.True(run.ExitCode == 0, $"remove-operator exited with {run.ExitCode}: {run.Error}");
        Assert.Null(await WithSessionsAsync(store => store.FindAsync(session.Token, cancellationToken)));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => WithSessionsAsync(store => store.StartAsync(accountId, enrolOnly: false, cancellationToken)));

        var account = await ReadAsync(name, cancellationToken);
        Assert.Equal(accountId, account.Id);
        Assert.Equal(AccountKind.Operator, account.Kind);
        Assert.Equal(Start + TimeSpan.FromMinutes(1), account.RemovedAt);
        Assert.Null(account.PasswordHash);
        Assert.False(account.MustChangePassword);
    }

    [Fact]
    public async Task The_database_refuses_a_session_for_a_removed_account_and_its_return_even_for_the_owner()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = NewName();
        await RunAsync(["create-operator", name], cancellationToken);
        await RunAsync(["remove-operator", name], cancellationToken);

        var insert = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsOwnerAsync(
            """
            INSERT INTO session (account_id, token_hash, enrol_only, started_at, last_used_at, idle_ends_at, ends_at)
            SELECT id, sha256('x'::bytea), false, now(), now(), now() + interval '1 minute', now() + interval '1 hour'
            FROM account WHERE user_name = @name
            """,
            name,
            cancellationToken));
        Assert.Equal("tr_session_account_is_not_removed", insert.ConstraintName);

        var unremove = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsOwnerAsync(
            "UPDATE account SET removed_at = NULL WHERE user_name = @name", name, cancellationToken));
        Assert.Equal("tr_account_removal_is_final", unremove.ConstraintName);
    }

    [Fact]
    public async Task A_session_started_while_a_removal_is_in_progress_waits_for_it_and_is_refused()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = NewName();
        await RunAsync(["create-operator", name], cancellationToken);

        // The removal, as remove-operator does it: lock the row, mark it removed, end the
        // sessions, and not commit yet.
        await using var remover = await database.OpenOwnerConnectionAsync(cancellationToken);
        await using var removal = await remover.BeginTransactionAsync(cancellationToken);
        await ExecuteAsync(
            remover,
            removal,
            """
            SELECT id FROM account WHERE user_name = @name FOR UPDATE;
            UPDATE account
                SET removed_at = now(), password_hash = NULL, password_expires_at = NULL, must_change_password = false
                WHERE user_name = @name;
            DELETE FROM session WHERE account_id = (SELECT id FROM account WHERE user_name = @name);
            """,
            name,
            cancellationToken);

        // A session started at the same moment, as the running app's restricted role.
        await using var starter = await database.OpenConnectionAsync(cancellationToken);
        var start = ExecuteAsync(
            starter,
            null,
            """
            INSERT INTO session (account_id, token_hash, enrol_only, started_at, last_used_at, idle_ends_at, ends_at)
            SELECT id, sha256(convert_to(@name, 'UTF8')), false, now(), now(), now() + interval '1 minute', now() + interval '1 hour'
            FROM account WHERE user_name = @name
            """,
            name,
            cancellationToken);

        await WaitUntilBlockedByAsync(waiting: starter, holding: remover, cancellationToken);
        await removal.CommitAsync(cancellationToken);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => start.WaitAsync(Patience, cancellationToken));
        Assert.Equal("tr_session_account_is_not_removed", refused.ConstraintName);
        Assert.Equal(0, await SessionCountAsync(name, cancellationToken));
    }

    [Fact]
    public async Task Remove_operator_with_an_unknown_name_exits_1_and_changes_nothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await AssertRefusedAsync(["remove-operator", NewName()], "no Operator named", cancellationToken);
    }

    [Fact]
    public async Task Remove_operator_with_a_Holders_Username_exits_1_and_changes_nothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = NewName();
        var holderId = await AddHolderAsync(name, cancellationToken);
        var session = await WithSessionsAsync(store => store.StartAsync(holderId, enrolOnly: false, cancellationToken));

        await AssertRefusedAsync(["remove-operator", name], "Holder", cancellationToken);

        Assert.NotNull(await WithSessionsAsync(store => store.FindAsync(session.Token, cancellationToken)));
    }

    private static string NewName() => "op_" + Guid.NewGuid().ToString("N")[..12];

    // The one-time password is the last line printed.
    private static SensitiveValue PasswordFrom(string output) =>
        new(output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1]);

    private async Task AssertRefusedAsync(string[] args, string reason, CancellationToken cancellationToken)
    {
        var before = await TableTextAsync(cancellationToken);

        var run = await RunAsync(args, cancellationToken);

        Assert.Equal(1, run.ExitCode);
        Assert.Contains(reason, run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
        Assert.Equal(before, await TableTextAsync(cancellationToken));
    }

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = await AdminCommands.RunAsync(args, database.Setting, _clock, output, error, cancellationToken);
        return (exitCode, output.ToString(), error.ToString());
    }

    private async Task<Account> ReadAsync(string name, CancellationToken cancellationToken)
    {
        await using var context = database.CreateAccountsContext();
        return await context.Accounts.AsNoTracking().SingleAsync(a => a.UserName == name, cancellationToken);
    }

    private async Task<int> CountAsync(string name, CancellationToken cancellationToken)
    {
        await using var context = database.CreateAccountsContext();
        return await context.Accounts.CountAsync(a => a.UserName == name, cancellationToken);
    }

    private async Task<long> AddHolderAsync(string name, CancellationToken cancellationToken)
    {
        await using var context = database.CreateAccountsContext();
        var holder = Account.CreateHolder(name, "Holder", _clock);
        context.Accounts.Add(holder);
        await context.SaveChangesAsync(cancellationToken);
        return holder.Id;
    }

    private async Task<T> WithSessionsAsync<T>(Func<SessionStore, Task<T>> use)
    {
        await using var context = database.CreateAccountsContext();
        return await use(new SessionStore(context, _clock));
    }

    private async Task<string> RowTextAsync(string name, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT a::text FROM account a WHERE user_name = @name", connection);
        command.Parameters.Add(new NpgsqlParameter("name", name));
        return (string)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    // Every account and session, as text, to show that a refused command changed nothing.
    private async Task<string> TableTextAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT coalesce((SELECT string_agg(a::text, '|' ORDER BY a.id) FROM account a), '')
                || '#' || coalesce((SELECT string_agg(s::text, '|' ORDER BY s.id) FROM session s), '')
            """,
            connection);
        return (string)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private async Task ExecuteAsOwnerAsync(string sql, string name, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenOwnerConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("name", name));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ExecuteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string sql,
        string name,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("name", name));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<long> SessionCountAsync(string name, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenOwnerConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM session s JOIN account a ON a.id = s.account_id WHERE a.user_name = @name",
            connection);
        command.Parameters.Add(new NpgsqlParameter("name", name));
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>
    /// Returns once PostgreSQL itself reports that one connection is waiting on a lock
    /// the other holds, so a test never has to guess with a sleep.
    /// </summary>
    private async Task WaitUntilBlockedByAsync(
        NpgsqlConnection waiting,
        NpgsqlConnection holding,
        CancellationToken cancellationToken)
    {
        await using var observer = await database.OpenOwnerConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT @holding = ANY(pg_blocking_pids(@waiting))",
            observer);
        command.Parameters.Add(new NpgsqlParameter<int>("holding", holding.ProcessID));
        command.Parameters.Add(new NpgsqlParameter<int>("waiting", waiting.ProcessID));

        var deadline = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < deadline)
        {
            if ((bool)(await command.ExecuteScalarAsync(cancellationToken))!)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
        }

        Assert.Fail("The session start never waited on the removal's lock.");
    }

    /// <summary>The app's clock, moved by the test (ADR 0014).</summary>
    private sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
