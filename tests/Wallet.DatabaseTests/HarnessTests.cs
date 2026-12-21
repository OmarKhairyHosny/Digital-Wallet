using Npgsql;
using Wallet.Database;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// The database test harness itself (ADR 0014): each test class gets a database of its
/// own on the server the environment names, migrated as the owner role and used as the
/// restricted role, and gone when the class is done.
/// </summary>
public sealed class HarnessTests(MigratedDatabase database, FreshDatabase another)
    : IClassFixture<MigratedDatabase>, IClassFixture<FreshDatabase>
{
    [Fact]
    public async Task The_tests_connect_as_the_restricted_role()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        Assert.Equal(DatabaseMigrator.AppRole, await ScalarAsync<string>(connection, "SELECT current_user", cancellationToken));
    }

    [Fact]
    public async Task The_database_was_migrated_by_the_owner_role_and_not_the_restricted_role()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);

        var owner = await ScalarAsync<string>(
            connection,
            "SELECT tableowner FROM pg_tables WHERE schemaname = 'public' AND tablename = 'compatibility_probe'",
            cancellationToken);

        Assert.NotEqual(DatabaseMigrator.AppRole, owner);
    }

    [Fact]
    public async Task Each_fixture_gets_a_database_of_its_own()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var first = await database.OpenConnectionAsync(cancellationToken);
        await using var second = await another.OpenConnectionAsync(cancellationToken);

        Assert.NotEqual(
            await ScalarAsync<string>(first, "SELECT current_database()", cancellationToken),
            await ScalarAsync<string>(second, "SELECT current_database()", cancellationToken));
    }

    [Fact]
    public async Task A_fresh_database_is_gone_once_it_is_disposed()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var fresh = new FreshDatabase();
        await fresh.InitializeAsync();
        var name = new NpgsqlConnectionStringBuilder(fresh.OwnerConnectionString).Database!;
        Assert.True(await ExistsOnServerAsync(name, cancellationToken));

        await fresh.DisposeAsync();

        Assert.False(await ExistsOnServerAsync(name, cancellationToken));
    }

    private static async Task<bool> ExistsOnServerAsync(string name, CancellationToken cancellationToken)
    {
        var ownerConnectionString = Environment.GetEnvironmentVariable(WalletDbContextFactory.OwnerConnectionSetting);
        await using var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(ownerConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @name)", connection);
        command.Parameters.Add(new NpgsqlParameter<string>("name", name));
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}
