using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wallet.Database;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Compatibility check for ADRs 0005 and 0013: the database's constraints are a second
/// line of defence, so when one refuses a write the code must be able to tell which kind
/// of refusal it was, on both sides of the split in ADR 0013.
/// Re-run when the PostgreSQL pin moves (ADR 0004).
/// </summary>
public sealed class ConstraintViolationTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    // PostgreSQL's SQLSTATE codes, which the driver names PostgresErrorCodes.CheckViolation
    // and PostgresErrorCodes.UniqueViolation.
    private const string CheckViolation = "23514";
    private const string UniqueViolation = "23505";

    [Fact]
    public async Task A_check_constraint_violation_through_EF_Core_is_recognisable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = database.CreateContext();
        context.CompatibilityProbes.Add(Probe(nonNegativeValue: -1));

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(cancellationToken));

        var cause = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(CheckViolation, cause.SqlState);
        Assert.Equal("ck_compatibility_probe_non_negative_value", cause.ConstraintName);
    }

    [Fact]
    public async Task A_unique_constraint_violation_through_EF_Core_is_recognisable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var key = Guid.NewGuid().ToString();

        await using (var first = database.CreateContext())
        {
            first.CompatibilityProbes.Add(Probe(key));
            await first.SaveChangesAsync(cancellationToken);
        }

        await using var second = database.CreateContext();
        second.CompatibilityProbes.Add(Probe(key));

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync(cancellationToken));

        var cause = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(UniqueViolation, cause.SqlState);
        Assert.Equal("ux_compatibility_probe_unique_key", cause.ConstraintName);
    }

    [Fact]
    public async Task A_check_constraint_violation_through_hand_written_SQL_is_recognisable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertAsync(Guid.NewGuid().ToString(), nonNegativeValue: -1, cancellationToken));

        Assert.Equal(CheckViolation, error.SqlState);
        Assert.Equal("ck_compatibility_probe_non_negative_value", error.ConstraintName);
    }

    [Fact]
    public async Task A_unique_constraint_violation_through_hand_written_SQL_is_recognisable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var key = Guid.NewGuid().ToString();
        await InsertAsync(key, nonNegativeValue: 0, cancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertAsync(key, nonNegativeValue: 0, cancellationToken));

        Assert.Equal(UniqueViolation, error.SqlState);
        Assert.Equal("ux_compatibility_probe_unique_key", error.ConstraintName);
    }

    private static CompatibilityProbe Probe(string? key = null, long nonNegativeValue = 0) =>
        new() { UniqueKey = key ?? Guid.NewGuid().ToString(), NonNegativeValue = nonNegativeValue };

    private async Task InsertAsync(string key, long nonNegativeValue, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO compatibility_probe (unique_key, signed_value, non_negative_value)
            VALUES (@unique_key, 0, @non_negative_value)
            """,
            connection);
        command.Parameters.Add(new NpgsqlParameter<string>("unique_key", key));
        command.Parameters.Add(new NpgsqlParameter<long>("non_negative_value", nonNegativeValue));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
