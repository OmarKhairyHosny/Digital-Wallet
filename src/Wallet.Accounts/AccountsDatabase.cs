using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Wallet.Accounts;

/// <summary>
/// How the running app reaches the database: as the restricted role, never the owner (ADR 0013).
/// </summary>
public static class AccountsDatabase
{
    /// <summary>
    /// The setting holding the restricted role's connection string. It comes from the
    /// environment (ADR 0015); <c>Wallet.Admin migrate</c> reads it too, for the role's password.
    /// </summary>
    public const string AppConnectionSetting = "WALLET_DB_APP_CONNECTION_STRING";

    // invalid_authorization_specification: the role does not exist.
    // invalid_password: the role exists but has another password, or none yet.
    private static readonly string[] SignInRefusals = [PostgresErrorCodes.InvalidAuthorizationSpecification, PostgresErrorCodes.InvalidPassword];

    /// <summary>
    /// Whether any migration has been applied to the database, as the restricted role sees it.
    /// It only reads: it never applies a migration (ADR 0013). A database that is migrated
    /// only part of the way still counts as migrated.
    /// </summary>
    /// <returns>
    /// False also when the restricted role cannot sign in, since migrating is what creates
    /// that role and sets its password.
    /// </returns>
    public static async Task<bool> HasBeenMigratedAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var context = new AccountsDbContext(
            new DbContextOptionsBuilder<AccountsDbContext>().UseNpgsql(connectionString).Options);

        try
        {
            return (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).Any();
        }
        catch (PostgresException error) when (SignInRefusals.Contains(error.SqlState))
        {
            return false;
        }
    }
}
