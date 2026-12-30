using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wallet.Admin;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Migrations are a separate step, run by a <c>Wallet.Admin</c> command with the owner role
/// (ADR 0013, ADR 0016).
/// </summary>
public sealed class AdminMigrateTests(FreshDatabase database) : IClassFixture<FreshDatabase>
{
    [Fact]
    public async Task Migrate_applies_every_migration_as_the_owner_and_leaves_the_restricted_role_in_place()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var output = new StringWriter();
        var error = new StringWriter();

        var exitCode = await AdminCommands.RunAsync(["migrate"], database.Setting, TimeProvider.System, output, error, cancellationToken);

        Assert.True(exitCode == 0, $"migrate exited with {exitCode}: {error}");

        await using var context = database.CreateContext();
        Assert.Empty(await context.Database.GetPendingMigrationsAsync(cancellationToken));
        Assert.NotEmpty(await context.Database.GetAppliedMigrationsAsync(cancellationToken));

        var owner = new NpgsqlConnectionStringBuilder(database.OwnerConnectionString).Username;
        Assert.Equal(owner, await ScalarAsync<string>(
            "SELECT tableowner FROM pg_tables WHERE schemaname = 'public' AND tablename = 'compatibility_probe'",
            cancellationToken));
        Assert.True(await ScalarAsync<bool>(
            "SELECT EXISTS (SELECT FROM pg_roles WHERE rolname = 'wallet_app')",
            cancellationToken));

        // The role belongs to the server and may come from another database; its grants
        // belong to this one, so they prove this database's migration made them.
        Assert.True(await ScalarAsync<bool>(
            "SELECT has_table_privilege('wallet_app', 'compatibility_probe', 'SELECT, INSERT, UPDATE, DELETE')",
            cancellationToken));
    }

    private async Task<T> ScalarAsync<T>(string sql, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}
