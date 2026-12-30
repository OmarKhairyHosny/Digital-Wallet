using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wallet.Accounts;
using Wallet.Admin;
using Wallet.Database;

namespace Wallet.DatabaseTests.Support;

/// <summary>
/// A <see cref="FreshDatabase"/> for one test class, migrated the way a developer and CI
/// migrate one: by the <c>Wallet.Admin migrate</c> command with the owner role. The tests
/// then connect as the restricted role the running app uses (ADR 0013, ADR 0014).
/// </summary>
public sealed class MigratedDatabase : IAsyncLifetime
{
    // The restricted role belongs to the whole server, and every migration sets its
    // password. With a database per test class, many classes migrate at the same moment,
    // and PostgreSQL then refuses some of those role changes. The tests migrate one
    // database at a time instead; the migrations themselves are unchanged.
    private static readonly SemaphoreSlim OneMigrationAtATime = new(1, 1);

    private readonly FreshDatabase _database = new();

    public async ValueTask InitializeAsync()
    {
        await _database.InitializeAsync();

        var error = new StringWriter();
        int exitCode;
        await OneMigrationAtATime.WaitAsync();
        try
        {
            exitCode = await AdminCommands.RunAsync(
                ["migrate"], _database.Setting, TimeProvider.System, TextWriter.Null, error, CancellationToken.None);
        }
        finally
        {
            OneMigrationAtATime.Release();
        }

        if (exitCode != 0)
        {
            throw new InvalidOperationException($"migrate exited with {exitCode}: {error}");
        }
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    /// <summary>
    /// The settings a <c>Wallet.Admin</c> command reads for this database: the owner
    /// connection string pointed at it, and the app connection string from the environment.
    /// </summary>
    public string? Setting(string name) => _database.Setting(name);

    /// <summary>How the restricted role reaches this database.</summary>
    public string AppConnectionString => _database.AppConnectionString;

    /// <summary>A context for the EF Core side of the split in ADR 0013, as the restricted role.</summary>
    public WalletDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql(AppConnectionString).Options);

    /// <summary>The context the running app reads and writes accounts with, as the restricted role.</summary>
    public AccountsDbContext CreateAccountsContext() =>
        new(new DbContextOptionsBuilder<AccountsDbContext>().UseNpgsql(AppConnectionString).Options);

    /// <summary>
    /// An open connection as the owner role, the role that migrates, for checking that a
    /// protection holds even for the owner (ADR 0013). The running app never connects so.
    /// </summary>
    public ValueTask<NpgsqlConnection> OpenOwnerConnectionAsync(CancellationToken cancellationToken) =>
        _database.OpenConnectionAsync(cancellationToken);

    /// <summary>
    /// An open connection for the hand-written SQL side of the split in ADR 0013, as the
    /// restricted role.
    /// </summary>
    public async ValueTask<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(AppConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
