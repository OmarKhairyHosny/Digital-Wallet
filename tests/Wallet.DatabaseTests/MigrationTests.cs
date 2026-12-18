using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Compatibility check for ADR 0013: EF Core migrations own the database structure.
/// Re-run when the PostgreSQL pin moves (ADR 0004).
/// </summary>
public sealed class MigrationTests(FreshDatabase database) : IClassFixture<FreshDatabase>
{
    [Fact]
    public async Task The_migrations_apply_to_an_empty_database()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = database.CreateContext();

        Assert.Empty(await PublicTablesAsync(cancellationToken));

        await context.Database.MigrateAsync(cancellationToken);

        Assert.Empty(await context.Database.GetPendingMigrationsAsync(cancellationToken));
        Assert.NotEmpty(await context.Database.GetAppliedMigrationsAsync(cancellationToken));
        Assert.Contains("compatibility_probe", await PublicTablesAsync(cancellationToken));
    }

    private async Task<List<string>> PublicTablesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'",
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var tables = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }
}
