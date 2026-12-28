using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Wallet.Accounts;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Migrations are a separate step: starting the app against a database that has not been
/// migrated fails rather than fixing itself (ADR 0013).
/// </summary>
/// <remarks>
/// Another database is migrated first, so the restricted role exists on the server and can
/// sign in whatever order the test classes run in. The app then reaches the unmigrated
/// database itself, rather than being refused at sign-in.
/// </remarks>
public sealed class UnmigratedStartTests(FreshDatabase database, AdminMigratedDatabase migratedElsewhere)
    : IClassFixture<FreshDatabase>, IClassFixture<AdminMigratedDatabase>
{
    [Fact]
    public async Task Starting_against_an_unmigrated_database_fails_clearly_and_does_not_migrate_it()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using (await migratedElsewhere.OpenAppConnectionAsync(cancellationToken))
        {
            // The restricted role can sign in, so a failure below is the migration check's.
        }

        var builder = WalletApi.CreateBuilder([$"--{WalletApi.PortSetting}=5098"]);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        TestKeysFolder.GiveTo(builder);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AccountsDatabase.AppConnectionSetting] = database.AppConnectionString,
        });
        await using var app = WalletApi.Build(builder);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(cancellationToken));

        Assert.Contains("not been migrated", error.Message, StringComparison.Ordinal);
        Assert.Contains("dotnet run --project src/Wallet.Admin -- migrate", error.Message, StringComparison.Ordinal);
        Assert.Empty(await TablesAsync(cancellationToken));
    }

    private async Task<List<string>> TablesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT tablename FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema')",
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
