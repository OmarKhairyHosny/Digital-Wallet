using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Wallet.Database;

/// <summary>
/// Brings a database up to date with the owner role, as the separate step ADR 0013 asks
/// for. Nothing in the running app calls this; <c>Wallet.Admin migrate</c> does.
/// </summary>
public static class DatabaseMigrator
{
    /// <summary>The restricted role the running app connects as, created by the migrations.</summary>
    public const string AppRole = "wallet_app";

    /// <summary>
    /// Applies every migration that has not been applied, as the owner role. When
    /// <paramref name="appRolePassword"/> is given, it then becomes the restricted role's password.
    /// </summary>
    public static async Task MigrateAsync(
        string ownerConnectionString,
        string? appRolePassword,
        CancellationToken cancellationToken)
    {
        await using (var context = new WalletDbContext(
            new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql(ownerConnectionString).Options))
        {
            await context.Database.MigrateAsync(cancellationToken);
        }

        if (!string.IsNullOrEmpty(appRolePassword))
        {
            await SetAppRolePasswordWithRetriesAsync(ownerConnectionString, appRolePassword, cancellationToken);
        }
    }

    /// <summary>
    /// The role belongs to the whole server, so two databases migrating at the same moment
    /// (the tests do this) can both change it at once. PostgreSQL then refuses one with
    /// "tuple concurrently updated", which is safe to try again.
    /// </summary>
    private static async Task SetAppRolePasswordWithRetriesAsync(
        string ownerConnectionString,
        string password,
        CancellationToken cancellationToken)
    {
        const int attempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await SetAppRolePasswordAsync(ownerConnectionString, password, cancellationToken);
                return;
            }
            catch (PostgresException error) when (attempt < attempts && IsConcurrentRoleChange(error))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), cancellationToken);
            }
        }
    }

    // PostgreSQL gives this no code of its own, only internal_error (XX000) and this text.
    private static bool IsConcurrentRoleChange(PostgresException error) =>
        error.SqlState == PostgresErrorCodes.InternalError &&
        error.MessageText == "tuple concurrently updated";

    private static async Task SetAppRolePasswordAsync(
        string ownerConnectionString,
        string password,
        CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        // ALTER ROLE cannot take a parameter, so the password travels as one into a setting
        // that lives only for this transaction, and the server quotes it with %L itself.
        await using (var carry = new NpgsqlCommand(
            "SELECT set_config('wallet.app_role_password', @password, true)",
            connection,
            transaction))
        {
            carry.Parameters.Add(new NpgsqlParameter<string>("password", password));
            await carry.ExecuteNonQueryAsync(cancellationToken);
        }

        // AppRole is a constant of ours, never input, so it may sit in the statement.
        await using (var alter = new NpgsqlCommand(
            $$"""
            DO $$
            BEGIN
                EXECUTE format('ALTER ROLE {{AppRole}} PASSWORD %L', current_setting('wallet.app_role_password'));
            END
            $$
            """,
            connection,
            transaction))
        {
            await alter.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
