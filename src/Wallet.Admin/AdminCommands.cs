using Npgsql;
using Wallet.Database;

namespace Wallet.Admin;

/// <summary>
/// The console commands, run with the owner role and never reachable over HTTP (ADR 0016).
/// Settings come from the environment (ADR 0015); <c>Program</c> passes the real one in.
/// </summary>
public static class AdminCommands
{
    private const string OwnerConnectionSetting = WalletDbContextFactory.OwnerConnectionSetting;
    private const string AppConnectionSetting = Wallet.Accounts.AccountsDatabase.AppConnectionSetting;

    private const string Usage =
        """
        Usage: Wallet.Admin <command>

        Commands:
          migrate   Apply every database migration with the owner role (ADR 0013).
        """;

    /// <returns>0 when the command succeeded, 1 when it failed, 2 when it was not understood.</returns>
    public static async Task<int> RunAsync(
        string[] args,
        Func<string, string?> setting,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (args is not ["migrate"])
        {
            await error.WriteLineAsync(Usage);
            return 2;
        }

        return await MigrateAsync(setting, output, error, cancellationToken);
    }

    private static async Task<int> MigrateAsync(
        Func<string, string?> setting,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var ownerConnectionString = setting(OwnerConnectionSetting);
        if (string.IsNullOrWhiteSpace(ownerConnectionString))
        {
            await error.WriteLineAsync(
                $"Set {OwnerConnectionSetting} to the owner role's connection string. .env.example shows the value.");
            return 1;
        }

        string? appRolePassword = null;
        var appConnectionString = setting(AppConnectionSetting);
        if (!string.IsNullOrWhiteSpace(appConnectionString))
        {
            var app = new NpgsqlConnectionStringBuilder(appConnectionString);
            if (app.Username != DatabaseMigrator.AppRole)
            {
                await error.WriteLineAsync(
                    $"{AppConnectionSetting} must connect as {DatabaseMigrator.AppRole}, the role the migrations create.");
                return 1;
            }

            appRolePassword = app.Password;
        }

        await DatabaseMigrator.MigrateAsync(ownerConnectionString, appRolePassword, cancellationToken);

        await output.WriteLineAsync("Every migration is applied.");
        if (appRolePassword is null)
        {
            await output.WriteLineAsync(
                $"{AppConnectionSetting} gives no password, so {DatabaseMigrator.AppRole}'s password was left as it was.");
        }

        return 0;
    }
}
