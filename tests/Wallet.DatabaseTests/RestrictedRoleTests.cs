using Npgsql;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// The running app connects as a restricted role, so "the database itself refuses" is a
/// permission and not a promise in our code (ADR 0013). It works with data; it never
/// changes structure.
/// </summary>
public sealed class RestrictedRoleTests(AdminMigratedDatabase database) : IClassFixture<AdminMigratedDatabase>
{
    // PostgreSQL's insufficient_privilege, which the driver names
    // PostgresErrorCodes.InsufficientPrivilege. "must be owner of table" is this code too.
    private const string InsufficientPrivilege = "42501";

    public static TheoryData<string> StructureChanges => new(
        "CREATE TABLE public.intruder (id bigint)",
        "CREATE SCHEMA intruder",
        "ALTER TABLE compatibility_probe ADD COLUMN intruder bigint",
        "ALTER TABLE compatibility_probe DROP CONSTRAINT ck_compatibility_probe_non_negative_value",
        "CREATE INDEX ix_intruder ON compatibility_probe (signed_value)",
        "DROP TABLE compatibility_probe",
        "TRUNCATE compatibility_probe");

    [Theory]
    [MemberData(nameof(StructureChanges))]
    public async Task The_restricted_role_cannot_change_the_structure(string statement)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenAppConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(statement, connection);

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(cancellationToken));

        Assert.Equal(InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task The_restricted_role_can_read_and_write_the_data_it_is_granted()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenAppConnectionAsync(cancellationToken);
        var key = Guid.NewGuid().ToString();

        var id = await ScalarAsync<long>(
            connection,
            "INSERT INTO compatibility_probe (unique_key, signed_value, non_negative_value) VALUES (@key, -5, 5) RETURNING id",
            key,
            cancellationToken);
        await ScalarAsync<object>(
            connection, "UPDATE compatibility_probe SET signed_value = 7 WHERE unique_key = @key", key, cancellationToken);

        Assert.Equal(7L, await ScalarAsync<long>(
            connection, "SELECT signed_value FROM compatibility_probe WHERE unique_key = @key", key, cancellationToken));

        await ScalarAsync<object>(
            connection, "DELETE FROM compatibility_probe WHERE unique_key = @key", key, cancellationToken);

        Assert.Equal(0L, await ScalarAsync<long>(
            connection, "SELECT count(*) FROM compatibility_probe WHERE unique_key = @key", key, cancellationToken));
        Assert.True(id > 0);
    }

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection,
        string sql,
        string key,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter<string>("key", key));
        return (T)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}
