using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wallet.Database;

namespace Wallet.DatabaseTests.Support;

/// <summary>
/// A <see cref="FreshDatabase"/> with every migration applied, for one test class.
/// </summary>
public sealed class MigratedDatabase : IAsyncLifetime
{
    private readonly FreshDatabase _database = new();

    public async ValueTask InitializeAsync()
    {
        await _database.InitializeAsync();

        await using var context = _database.CreateContext();
        await context.Database.MigrateAsync();
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    /// <inheritdoc cref="FreshDatabase.CreateContext"/>
    public WalletDbContext CreateContext() => _database.CreateContext();

    /// <inheritdoc cref="FreshDatabase.OpenConnectionAsync"/>
    public ValueTask<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken) =>
        _database.OpenConnectionAsync(cancellationToken);
}
