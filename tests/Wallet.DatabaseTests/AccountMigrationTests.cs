using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// The account store arrives as a new migration on top of the ones already applied, so a
/// database that is already at the previous migration migrates without losing anything.
/// </summary>
public sealed class AccountMigrationTests(FreshDatabase database) : IClassFixture<FreshDatabase>
{
    private const string PreviousMigration = "20261220175549_CreateRestrictedAppRole";

    [Fact]
    public async Task A_database_at_the_previous_migration_migrates_to_the_account_store()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = database.CreateContext();
        await context.GetService<IMigrator>().MigrateAsync(PreviousMigration, cancellationToken);

        Assert.Equal(PreviousMigration, (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).Last());
        Assert.False(await AccountTableExistsAsync(cancellationToken));
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        await using (var insert = new NpgsqlCommand(
            "INSERT INTO compatibility_probe (unique_key, signed_value, non_negative_value) VALUES ('kept', 1, 1)",
            connection))
        {
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await context.Database.MigrateAsync(cancellationToken);

        Assert.Empty(await context.Database.GetPendingMigrationsAsync(cancellationToken));
        Assert.True(await AccountTableExistsAsync(cancellationToken));
        Assert.Equal(1, await context.CompatibilityProbes.CountAsync(p => p.UniqueKey == "kept", cancellationToken));
    }

    private async Task<bool> AccountTableExistsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'account')",
            connection);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}
