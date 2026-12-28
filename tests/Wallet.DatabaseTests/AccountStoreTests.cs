using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wallet.Accounts;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// The one account store with a fixed kind (ADR 0011): the database itself holds the rules
/// for the kind, the name and the Display Name, for every writer (ADR 0013).
/// </summary>
public sealed class AccountStoreTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    // PostgreSQL's SQLSTATE codes, as the driver names them in PostgresErrorCodes.
    private const string CheckViolation = "23514";
    private const string UniqueViolation = "23505";
    private const string IntegrityConstraintViolation = "23000";
    private const string NotNullViolation = "23502";
    private const string InsufficientPrivilege = "42501";

    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly FixedClock _clock = new(Now);

    [Fact]
    public async Task A_Holder_and_an_Operator_are_stored_as_the_restricted_role_and_read_back_with_their_kind()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var holderName = NewName();
        var operatorName = NewName();

        await using (var context = database.CreateAccountsContext())
        {
            context.Accounts.Add(Account.CreateHolder(holderName, "Omar Khairy", _clock));
            context.Accounts.Add(Account.CreateOperator(operatorName, _clock));
            await context.SaveChangesAsync(cancellationToken);
        }

        await using var reader = database.CreateAccountsContext();
        var holder = await reader.Accounts.SingleAsync(a => a.UserName == holderName, cancellationToken);
        var @operator = await reader.Accounts.SingleAsync(a => a.UserName == operatorName, cancellationToken);

        Assert.Equal(AccountKind.Holder, holder.Kind);
        Assert.Equal("Omar Khairy", holder.DisplayName);
        Assert.Equal(Now, holder.CreatedAt);
        Assert.True(holder.Id > 0);

        Assert.Equal(AccountKind.Operator, @operator.Kind);
        Assert.Null(@operator.DisplayName);
        Assert.Equal(Now, @operator.CreatedAt);
        Assert.NotEqual(holder.Id, @operator.Id);
    }

    [Fact]
    public async Task A_name_is_stored_in_lowercase()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = NewName();

        await using (var context = database.CreateAccountsContext())
        {
            context.Accounts.Add(Account.CreateHolder(name.ToUpperInvariant(), "Omar", _clock));
            await context.SaveChangesAsync(cancellationToken);
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        Assert.Equal(1L, await ScalarAsync<long>(
            connection, "SELECT count(*) FROM account WHERE user_name = @name", cancellationToken, ("name", name)));
    }

    public static TheoryData<string, string> KindChanges => new()
    {
        { "holder", "operator" },
        { "operator", "holder" },
    };

    [Theory]
    [MemberData(nameof(KindChanges))]
    public async Task The_restricted_role_cannot_change_the_kind(string from, string to)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        await AssertKindChangeIsRefusedAsync(connection, from, to, cancellationToken);
    }

    [Theory]
    [MemberData(nameof(KindChanges))]
    public async Task The_owner_role_cannot_change_the_kind_either(string from, string to)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenOwnerConnectionAsync(cancellationToken);

        await AssertKindChangeIsRefusedAsync(connection, from, to, cancellationToken);
    }

    [Fact]
    public async Task Setting_the_kind_to_the_kind_it_already_has_is_not_a_change()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var id = await InsertAsync(connection, "holder", NewName(), "Omar", cancellationToken);

        await ExecuteAsync(
            connection, "UPDATE account SET kind = 'holder' WHERE id = @id", cancellationToken, ("id", id));

        Assert.Equal("holder", await KindOfAsync(connection, id, cancellationToken));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("Holder")]
    [InlineData("OPERATOR")]
    [InlineData("")]
    public async Task A_kind_other_than_the_two_is_refused(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertAsync(connection, kind, NewName(), "Omar", cancellationToken));

        Assert.Equal(CheckViolation, error.SqlState);
        Assert.Equal("ck_account_kind", error.ConstraintName);
    }

    [Fact]
    public async Task No_kind_is_refused()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertAsync(connection, null, NewName(), null, cancellationToken));

        Assert.Equal(NotNullViolation, error.SqlState);
    }

    public static TheoryData<string, string> SameNameMixes => new()
    {
        { "holder", "holder" },
        { "holder", "operator" },
        { "operator", "holder" },
        { "operator", "operator" },
    };

    [Theory]
    [MemberData(nameof(SameNameMixes))]
    public async Task A_second_account_with_the_same_name_in_other_capitals_is_refused(string first, string second)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var name = NewName();

        await using (var context = database.CreateAccountsContext())
        {
            context.Accounts.Add(Create(first, name));
            await context.SaveChangesAsync(cancellationToken);
        }

        await using var again = database.CreateAccountsContext();
        again.Accounts.Add(Create(second, name.ToUpperInvariant()));

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => again.SaveChangesAsync(cancellationToken));

        var cause = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(UniqueViolation, cause.SqlState);
        Assert.Equal("ux_account_user_name", cause.ConstraintName);
    }

    [Theory]
    [MemberData(nameof(SameNameMixes))]
    public async Task A_second_account_with_the_same_name_through_hand_written_SQL_is_refused(string first, string second)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var name = NewName();
        await InsertAsync(connection, first, name, DisplayNameFor(first), cancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertAsync(connection, second, name, DisplayNameFor(second), cancellationToken));

        Assert.Equal(UniqueViolation, error.SqlState);
        Assert.Equal("ux_account_user_name", error.ConstraintName);
    }

    public static TheoryData<string, string> NamesThatBreakTheRule
    {
        get
        {
            var data = new TheoryData<string, string>();
            string[] names =
            [
                "",
                "ab",
                new string('a', 21),
                "Omar_1",
                "OMAR_1",
                "omar 1",
                "omar-1",
                "josé",
                "عمر_1",
                "omar\n",
            ];
            foreach (var kind in new[] { "holder", "operator" })
            {
                foreach (var name in names)
                {
                    data.Add(kind, name);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(NamesThatBreakTheRule))]
    public async Task An_account_whose_name_breaks_the_rule_or_is_not_lowercase_is_refused(string kind, string name)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertAsync(connection, kind, name, DisplayNameFor(kind), cancellationToken));

        Assert.Equal(CheckViolation, error.SqlState);
        Assert.Equal("ck_account_user_name", error.ConstraintName);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(20)]
    public async Task A_name_of_three_to_twenty_characters_is_accepted(int length)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var name = NewName(length);

        await InsertAsync(connection, "holder", name, "Omar", cancellationToken);
    }

    public static TheoryData<string?> DisplayNamesThatBreakTheRule => new(
        null,
        "",
        new string('a', 51),
        "Omar\nKhairy",
        "Omar\rKhairy",
        "Omar\tKhairy",
        "Omar\u007F",
        "Omar\u0085",
        "Omar\u2028Khairy");

    [Theory]
    [MemberData(nameof(DisplayNamesThatBreakTheRule))]
    public async Task A_Holder_without_a_Display_Name_of_one_to_fifty_characters_is_refused(string? displayName)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertAsync(connection, "holder", NewName(), displayName, cancellationToken));

        Assert.Equal(CheckViolation, error.SqlState);
        Assert.Equal("ck_account_display_name", error.ConstraintName);
    }

    [Theory]
    [InlineData("O")]
    [InlineData("عمر خيري")]
    public async Task A_Holder_with_a_Display_Name_that_follows_the_rule_is_accepted(string displayName)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        await InsertAsync(connection, "holder", NewName(), displayName, cancellationToken);
    }

    [Fact]
    public async Task Fifty_characters_are_counted_as_characters_not_bytes()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        await InsertAsync(connection, "holder", NewName(), new string('a', 50), cancellationToken);
        await InsertAsync(
            connection, "holder", NewName(), string.Concat(Enumerable.Repeat("🙂", 50)), cancellationToken);
    }

    [Fact]
    public async Task An_Operator_with_a_Display_Name_is_refused()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertAsync(connection, "operator", NewName(), "Support", cancellationToken));

        Assert.Equal(CheckViolation, error.SqlState);
        Assert.Equal("ck_account_display_name", error.ConstraintName);
    }

    [Fact]
    public async Task The_restricted_role_can_read_insert_and_update_an_account_but_cannot_delete_one()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var id = await InsertAsync(connection, "holder", NewName(), "Omar", cancellationToken);

        await ExecuteAsync(
            connection, "UPDATE account SET display_name = 'Omar K' WHERE id = @id", cancellationToken, ("id", id));
        Assert.Equal("Omar K", await ScalarAsync<string>(
            connection, "SELECT display_name FROM account WHERE id = @id", cancellationToken, ("id", id)));

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(connection, "DELETE FROM account WHERE id = @id", cancellationToken, ("id", id)));

        Assert.Equal(InsufficientPrivilege, error.SqlState);
        Assert.Equal(1L, await ScalarAsync<long>(
            connection, "SELECT count(*) FROM account WHERE id = @id", cancellationToken, ("id", id)));
    }

    [Fact]
    public async Task The_restricted_role_cannot_empty_the_table()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(connection, "TRUNCATE account", cancellationToken));

        Assert.Equal(InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task There_is_no_column_for_an_email_address_or_a_phone_number()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'account'",
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var columns = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(0));
        }

        Assert.NotEmpty(columns);
        Assert.DoesNotContain(columns, column => column.Contains("mail", StringComparison.Ordinal));
        Assert.DoesNotContain(columns, column => column.Contains("phone", StringComparison.Ordinal));
    }

    private static async Task AssertKindChangeIsRefusedAsync(
        NpgsqlConnection connection,
        string from,
        string to,
        CancellationToken cancellationToken)
    {
        var id = await InsertAsync(connection, from, NewName(), DisplayNameFor(from), cancellationToken);

        // The Display Name changes too, so the row still passes every check constraint
        // with its new kind: only the fixed kind can refuse it.
        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connection,
            "UPDATE account SET kind = @kind, display_name = @display_name WHERE id = @id",
            cancellationToken,
            ("kind", to),
            ("display_name", DisplayNameFor(to)),
            ("id", id)));

        Assert.Equal(IntegrityConstraintViolation, error.SqlState);
        Assert.Equal("tr_account_kind_is_fixed", error.ConstraintName);
        Assert.Equal(from, await KindOfAsync(connection, id, cancellationToken));
    }

    private Account Create(string kind, string name) => kind == "holder"
        ? Account.CreateHolder(name, "Omar", _clock)
        : Account.CreateOperator(name, _clock);

    private static string? DisplayNameFor(string kind) => kind == "holder" ? "Omar" : null;

    // Lowercase letters and digits from a new Guid: unique for each test, within the rule.
    private static string NewName(int length = 16) => ("n" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"))[..length];

    private static async Task<long> InsertAsync(
        NpgsqlConnection connection,
        string? kind,
        string name,
        string? displayName,
        CancellationToken cancellationToken) =>
        await ScalarAsync<long>(
            connection,
            "INSERT INTO account (kind, user_name, display_name, created_at) VALUES (@kind, @name, @display_name, @created_at) RETURNING id",
            cancellationToken,
            ("kind", kind),
            ("name", name),
            ("display_name", displayName),
            ("created_at", Now));

    private static Task<string> KindOfAsync(NpgsqlConnection connection, long id, CancellationToken cancellationToken) =>
        ScalarAsync<string>(connection, "SELECT kind FROM account WHERE id = @id", cancellationToken, ("id", id));

    private static async Task ExecuteAsync(
        NpgsqlConnection connection,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(connection, sql, parameters);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(connection, sql, parameters);
        return (T)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, string sql, (string Name, object? Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(value switch
            {
                null => new NpgsqlParameter(name, NpgsqlTypes.NpgsqlDbType.Text) { Value = DBNull.Value },
                _ => new NpgsqlParameter(name, value),
            });
        }

        return command;
    }

    /// <summary>The app's clock standing still, so a stored time can be checked (ADR 0014).</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
