using Npgsql;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Compatibility check for ADRs 0006 and 0008: row locks, <c>SKIP LOCKED</c>, and the
/// lock timeout behave through the driver as those decisions assume.
/// Re-run when the PostgreSQL pin moves (ADR 0004).
/// </summary>
public sealed class RowLockTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    // Long enough that a slow machine does not fail a healthy run, and only ever
    // waited out in full when something is wrong.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_row_lock_makes_a_second_transaction_wait_until_the_first_ends()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var row = await InsertRowAsync(cancellationToken);

        await using var first = await database.OpenConnectionAsync(cancellationToken);
        await using var firstTransaction = await first.BeginTransactionAsync(cancellationToken);
        await LockRowsAsync(firstTransaction, [row], cancellationToken);

        await using var second = await database.OpenConnectionAsync(cancellationToken);
        await using var secondTransaction = await second.BeginTransactionAsync(cancellationToken);
        var secondLock = LockRowsAsync(secondTransaction, [row], cancellationToken);

        await WaitUntilBlockedByAsync(waiting: second, holding: first, cancellationToken);
        Assert.False(secondLock.IsCompleted, "The second transaction got the row while the first held it.");

        await firstTransaction.CommitAsync(cancellationToken);

        Assert.Equal([row], await secondLock.WaitAsync(Patience, cancellationToken));
    }

    [Fact]
    public async Task Skip_locked_skips_the_locked_row_and_takes_the_free_one()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var lockedRow = await InsertRowAsync(cancellationToken);
        var freeRow = await InsertRowAsync(cancellationToken);

        await using var first = await database.OpenConnectionAsync(cancellationToken);
        await using var firstTransaction = await first.BeginTransactionAsync(cancellationToken);
        await LockRowsAsync(firstTransaction, [lockedRow], cancellationToken);

        await using var second = await database.OpenConnectionAsync(cancellationToken);
        await using var secondTransaction = await second.BeginTransactionAsync(cancellationToken);
        var claimed = await LockRowsAsync(secondTransaction, [lockedRow, freeRow], cancellationToken, skipLocked: true)
            .WaitAsync(Patience, cancellationToken);

        Assert.Equal([freeRow], claimed);
    }

    [Fact]
    public async Task A_lock_timeout_ends_a_waiting_transaction_with_a_recognisable_error()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var row = await InsertRowAsync(cancellationToken);

        await using var first = await database.OpenConnectionAsync(cancellationToken);
        await using var firstTransaction = await first.BeginTransactionAsync(cancellationToken);
        await LockRowsAsync(firstTransaction, [row], cancellationToken);

        await using var second = await database.OpenConnectionAsync(cancellationToken);
        await using var secondTransaction = await second.BeginTransactionAsync(cancellationToken);
        await SetLockTimeoutAsync(secondTransaction, TimeSpan.FromMilliseconds(200), cancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => LockRowsAsync(secondTransaction, [row], cancellationToken).WaitAsync(Patience, cancellationToken));

        // 55P03 is PostgreSQL's lock_not_available, which the driver names
        // PostgresErrorCodes.LockNotAvailable.
        Assert.Equal("55P03", error.SqlState);

        // The transaction is over: PostgreSQL refuses anything more in it until it is rolled back.
        // 25P02 is in_failed_sql_transaction, PostgresErrorCodes.InFailedSqlTransaction.
        var afterwards = await Assert.ThrowsAsync<PostgresException>(
            () => LockRowsAsync(secondTransaction, [row], cancellationToken, skipLocked: true));
        Assert.Equal("25P02", afterwards.SqlState);
    }

    /// <summary>
    /// Sets the timeout for this transaction only, with the value as a parameter,
    /// which <c>SET LOCAL</c> cannot take (ADRs 0006 and 0013).
    /// </summary>
    private static async Task SetLockTimeoutAsync(
        NpgsqlTransaction transaction,
        TimeSpan lockTimeout,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT set_config('lock_timeout', @lock_timeout, true)",
            transaction.Connection,
            transaction);
        // A bare number is read as milliseconds.
        command.Parameters.Add(new NpgsqlParameter<string>(
            "lock_timeout",
            ((long)lockTimeout.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<long> InsertRowAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO compatibility_probe (unique_key, signed_value, non_negative_value)
            VALUES (@unique_key, 0, 0)
            RETURNING id
            """,
            connection);
        command.Parameters.Add(new NpgsqlParameter<string>("unique_key", Guid.NewGuid().ToString()));

        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>Locks the rows inside the transaction and returns the ones it got, in order.</summary>
    private static async Task<long[]> LockRowsAsync(
        NpgsqlTransaction transaction,
        long[] rows,
        CancellationToken cancellationToken,
        bool skipLocked = false)
    {
        await using var command = new NpgsqlCommand(
            skipLocked
                ? "SELECT id FROM compatibility_probe WHERE id = ANY(@rows) ORDER BY id FOR UPDATE SKIP LOCKED"
                : "SELECT id FROM compatibility_probe WHERE id = ANY(@rows) ORDER BY id FOR UPDATE",
            transaction.Connection,
            transaction);
        command.Parameters.Add(new NpgsqlParameter<long[]>("rows", rows));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var locked = new List<long>();
        while (await reader.ReadAsync(cancellationToken))
        {
            locked.Add(reader.GetInt64(0));
        }

        return [.. locked];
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
        await using var observer = await database.OpenConnectionAsync(cancellationToken);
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

        Assert.Fail("The second transaction never waited on the first transaction's lock.");
    }
}
