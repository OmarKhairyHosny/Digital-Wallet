using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wallet.Accounts;
using Wallet.Database;

namespace Wallet.Admin;

/// <summary>
/// The console commands, run with the owner role and never reachable over HTTP (ADR 0016).
/// Settings come from the environment (ADR 0015) and times from the clock passed in
/// (ADR 0014); <c>Program</c> passes the real ones in.
/// </summary>
public static class AdminCommands
{
    private const string OwnerConnectionSetting = WalletDbContextFactory.OwnerConnectionSetting;
    private const string AppConnectionSetting = Wallet.Accounts.AccountsDatabase.AppConnectionSetting;

    private const string Usage =
        """
        Usage: Wallet.Admin <command>

        Commands:
          migrate                 Apply every database migration with the owner role (ADR 0013).
          create-operator <name>  Create an Operator and print a one-time password, once. It is
                                  valid for 24 hours and must be changed at the first sign-in.
                                  For an Operator who has not finished the first sign-in, print
                                  a new one instead: the old one stops working and their
                                  sessions end.
          remove-operator <name>  End all the Operator's sessions and mark the account as
                                  removed, so it can never sign in again. Its name stays taken.
        """;

    /// <returns>0 when the command succeeded, 1 when it failed, 2 when it was not understood.</returns>
    public static async Task<int> RunAsync(
        string[] args,
        Func<string, string?> setting,
        TimeProvider clock,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        switch (args)
        {
            case ["migrate"]:
                return await MigrateAsync(setting, output, error, cancellationToken);
            case ["create-operator", var name]:
                return await CreateOperatorAsync(name, setting, clock, output, error, cancellationToken);
            case ["remove-operator", var name]:
                return await RemoveOperatorAsync(name, setting, clock, output, error, cancellationToken);
            default:
                await error.WriteLineAsync(Usage);
                return 2;
        }
    }

    private static async Task<int> CreateOperatorAsync(
        string name,
        Func<string, string?> setting,
        TimeProvider clock,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var ownerConnectionString = await OwnerConnectionStringAsync(setting, error);
        if (ownerConnectionString is null)
        {
            return 1;
        }

        OperatorCreation created;
        try
        {
            await using var context = OwnerContext(ownerConnectionString);
            created = await new OperatorAccounts(context, clock).CreateAsync(name, cancellationToken);
        }
        catch (Exception failure) when (failure is NpgsqlException or DbUpdateException)
        {
            await error.WriteLineAsync($"The database could not be reached or refused the change: {failure.Message}");
            return 1;
        }

        if (created.Refusal is not null)
        {
            await error.WriteLineAsync(created.Refusal);
            return 1;
        }

        await output.WriteLineAsync(created.ReplacedEarlierPassword
            ? $"Operator {created.Name} has a new one-time password. The old one no longer works, and {created.SessionsEnded} session(s) ended."
            : $"Operator {created.Name} is created.");
        await output.WriteLineAsync(
            $"One-time password, shown this once. It works until {created.ExpiresAt:yyyy-MM-dd HH:mm:ss} UTC and must be changed at the first sign-in:");

        // The one place the password is written out: the person running the command hands it over.
        await output.WriteLineAsync(created.Password!.Reveal());
        return 0;
    }

    private static async Task<int> RemoveOperatorAsync(
        string name,
        Func<string, string?> setting,
        TimeProvider clock,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var ownerConnectionString = await OwnerConnectionStringAsync(setting, error);
        if (ownerConnectionString is null)
        {
            return 1;
        }

        OperatorRemoval removed;
        try
        {
            await using var context = OwnerContext(ownerConnectionString);
            removed = await new OperatorAccounts(context, clock).RemoveAsync(name, cancellationToken);
        }
        catch (Exception failure) when (failure is NpgsqlException or DbUpdateException)
        {
            await error.WriteLineAsync($"The database could not be reached or refused the change: {failure.Message}");
            return 1;
        }

        if (removed.Refusal is not null)
        {
            await error.WriteLineAsync(removed.Refusal);
            return 1;
        }

        await output.WriteLineAsync(
            $"Operator {removed.Name} is removed and can never sign in again. {removed.SessionsEnded} session(s) ended.");
        return 0;
    }

    // Both Operator commands connect with the owner role, like migrate.
    private static AccountsDbContext OwnerContext(string ownerConnectionString) =>
        new(new DbContextOptionsBuilder<AccountsDbContext>().UseNpgsql(ownerConnectionString).Options);

    private static async Task<string?> OwnerConnectionStringAsync(Func<string, string?> setting, TextWriter error)
    {
        var ownerConnectionString = setting(OwnerConnectionSetting);
        if (string.IsNullOrWhiteSpace(ownerConnectionString))
        {
            await error.WriteLineAsync(
                $"Set {OwnerConnectionSetting} to the owner role's connection string. .env.example shows the value.");
            return null;
        }

        return ownerConnectionString;
    }

    private static async Task<int> MigrateAsync(
        Func<string, string?> setting,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var ownerConnectionString = await OwnerConnectionStringAsync(setting, error);
        if (ownerConnectionString is null)
        {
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
