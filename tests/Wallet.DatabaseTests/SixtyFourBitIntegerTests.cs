using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wallet.Database;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Compatibility check for ADRs 0003 and 0005: amounts are whole Halalas in 64-bit
/// integers, and must come back from PostgreSQL exactly as they went in, on both
/// sides of the split in ADR 0013. Re-run when the PostgreSQL pin moves (ADR 0004).
/// </summary>
public sealed class SixtyFourBitIntegerTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    // The ends of the 64-bit range, the values around zero, and the first whole
    // number a floating-point double cannot hold (2^53 + 1). Each is paired with
    // its decimal digits, written out by hand, to compare with what PostgreSQL stored.
    public static TheoryData<long, string> Values => new()
    {
        { long.MinValue, "-9223372036854775808" },
        { -1, "-1" },
        { 0, "0" },
        { 9_007_199_254_740_993, "9007199254740993" },
        { long.MaxValue, "9223372036854775807" },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public async Task A_64_bit_integer_round_trips_unchanged_through_EF_Core(long value, string digits)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var key = Guid.NewGuid().ToString();

        await using (var writing = database.CreateContext())
        {
            writing.CompatibilityProbes.Add(new CompatibilityProbe { UniqueKey = key, SignedValue = value });
            await writing.SaveChangesAsync(cancellationToken);
        }

        await using var reading = database.CreateContext();
        var read = await reading.CompatibilityProbes
            .AsNoTracking()
            .SingleAsync(probe => probe.UniqueKey == key, cancellationToken);

        Assert.Equal(value, read.SignedValue);
        Assert.Equal(digits, await StoredDigitsAsync(key, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(Values))]
    public async Task A_64_bit_integer_round_trips_unchanged_through_hand_written_SQL_with_parameters(
        long value,
        string digits)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var key = Guid.NewGuid().ToString();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO compatibility_probe (unique_key, signed_value, non_negative_value)
            VALUES (@unique_key, @signed_value, 0)
            """,
            connection))
        {
            insert.Parameters.Add(new NpgsqlParameter<string>("unique_key", key));
            insert.Parameters.Add(new NpgsqlParameter<long>("signed_value", value));
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        // Matching on the value as a parameter proves it is also sent unchanged in a comparison.
        await using var select = new NpgsqlCommand(
            """
            SELECT signed_value, pg_typeof(signed_value)::text
            FROM compatibility_probe
            WHERE unique_key = @unique_key AND signed_value = @signed_value
            """,
            connection);
        select.Parameters.Add(new NpgsqlParameter<string>("unique_key", key));
        select.Parameters.Add(new NpgsqlParameter<long>("signed_value", value));

        await using (var reader = await select.ExecuteReaderAsync(cancellationToken))
        {
            Assert.True(await reader.ReadAsync(cancellationToken), "The row was not found by its value.");
            Assert.Equal(typeof(long), reader.GetFieldType(0));
            Assert.Equal(value, reader.GetInt64(0));
            Assert.Equal("bigint", reader.GetString(1));
        }

        Assert.Equal(digits, await StoredDigitsAsync(key, cancellationToken));
    }

    private async Task<string> StoredDigitsAsync(string key, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT signed_value::text FROM compatibility_probe WHERE unique_key = @unique_key",
            connection);
        command.Parameters.Add(new NpgsqlParameter<string>("unique_key", key));

        return (string)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}
