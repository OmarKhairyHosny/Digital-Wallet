using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// Stops the app from starting against a database that has not been migrated. It never
/// migrates: that is a separate step, run with the owner role (ADR 0013).
/// </summary>
internal sealed class DatabaseMigratedCheck(IConfiguration configuration) : IHostedService
{
    private const string MigrateCommand = "dotnet run --project src/Wallet.Admin -- migrate";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var connectionString = configuration[AccountsDatabase.AppConnectionSetting];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Set {AccountsDatabase.AppConnectionSetting} to the restricted role's connection string. " +
                ".env.example shows the value.");
        }

        if (!await AccountsDatabase.HasBeenMigratedAsync(connectionString, cancellationToken))
        {
            throw new InvalidOperationException(
                "The database has not been migrated, or the restricted role it names cannot sign in. " +
                "The app does not migrate it. Run the migrations with the owner role first: " +
                $"`{MigrateCommand}`.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
