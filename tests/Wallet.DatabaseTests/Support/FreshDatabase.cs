using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wallet.Database;

namespace Wallet.DatabaseTests.Support;

/// <summary>
/// An empty database of its own on the PostgreSQL server the environment names,
/// created for one test class and dropped when that class is done (ADR 0014).
/// </summary>
public sealed class FreshDatabase : IAsyncLifetime
{
    private const string OwnerConnectionSetting = WalletDbContextFactory.OwnerConnectionSetting;
    private const string AppConnectionSetting = Wallet.Accounts.AccountsDatabase.AppConnectionSetting;

    // Generated here, never taken from input, so it is safe to place in the
    // CREATE and DROP statements, which cannot take a parameter for a name.
    private readonly string _name = $"wallet_test_{Guid.NewGuid():N}";

    private NpgsqlDataSource? _dataSource;

    private NpgsqlDataSource DataSource =>
        _dataSource ?? throw new InvalidOperationException("The database has not been created yet.");

    /// <summary>How the owner role reaches this database: the role that migrates (ADR 0013).</summary>
    public string OwnerConnectionString => new NpgsqlConnectionStringBuilder(ReadOwnerConnectionString())
    {
        Database = _name,
    }.ConnectionString;

    /// <summary>
    /// How the restricted role reaches this database: the role the running app uses (ADR 0013).
    /// The server and port are the owner's. The password is the one in the app connection
    /// string the environment gives, and none when it gives none, as in CI, where local
    /// connections need no password.
    /// Unpooled, so each connection really closes when disposed: an owner that is not a
    /// superuser, as in CI, may not end the restricted role's connections when it drops
    /// the database.
    /// </summary>
    public string AppConnectionString => new NpgsqlConnectionStringBuilder(ReadOwnerConnectionString())
    {
        Database = _name,
        Username = DatabaseMigrator.AppRole,
        Password = ReadAppPassword(),
        Pooling = false,
    }.ConnectionString;

    /// <summary>
    /// The settings a command that migrates this database reads: the owner connection
    /// string pointed at this database, and the app connection string from the environment.
    /// </summary>
    public string? Setting(string name) => name switch
    {
        OwnerConnectionSetting => OwnerConnectionString,
        AppConnectionSetting => AppConnectionString,
        _ => Environment.GetEnvironmentVariable(name),
    };

    public async ValueTask InitializeAsync()
    {
        await RunOnServerAsync($"CREATE DATABASE {_name}");
        _dataSource = NpgsqlDataSource.Create(OwnerConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        if (_dataSource is null)
        {
            return;
        }

        await _dataSource.DisposeAsync();
        await RunOnServerAsync($"DROP DATABASE IF EXISTS {_name} WITH (FORCE)");
    }

    /// <summary>A context for the EF Core side of the split in ADR 0013.</summary>
    public WalletDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql(DataSource).Options);

    /// <summary>An open connection for the hand-written SQL side of the split in ADR 0013.</summary>
    public ValueTask<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken) =>
        DataSource.OpenConnectionAsync(cancellationToken);

    private static string ReadOwnerConnectionString()
    {
        var value = Environment.GetEnvironmentVariable(OwnerConnectionSetting);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"Set {OwnerConnectionSetting} to an owner-role connection string for a running " +
                "PostgreSQL 18. `docker compose up -d` starts one; .env.example shows the value.");
        }

        return value;
    }

    private static string? ReadAppPassword()
    {
        var value = Environment.GetEnvironmentVariable(AppConnectionSetting);
        return string.IsNullOrWhiteSpace(value) ? null : new NpgsqlConnectionStringBuilder(value).Password;
    }

    private static async Task RunOnServerAsync(string statement)
    {
        // Unpooled, so no idle connection to the server outlives the statement.
        var connectionString = new NpgsqlConnectionStringBuilder(ReadOwnerConnectionString())
        {
            Pooling = false,
        };

        await using var connection = new NpgsqlConnection(connectionString.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(statement, connection);
        await command.ExecuteNonQueryAsync();
    }
}
