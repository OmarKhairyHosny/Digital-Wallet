using Npgsql;

namespace Wallet.DatabaseTests.Support;

/// <summary>
/// The name the tests from #5 use for a <see cref="MigratedDatabase"/>: migrated by the
/// <c>Wallet.Admin migrate</c> command with the owner role (ADR 0013), for one test class.
/// </summary>
public sealed class AdminMigratedDatabase : IAsyncLifetime
{
    private readonly MigratedDatabase _database = new();

    public ValueTask InitializeAsync() => _database.InitializeAsync();

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    /// <summary>An open connection as the restricted role the running app uses.</summary>
    public async Task<NpgsqlConnection> OpenAppConnectionAsync(CancellationToken cancellationToken) =>
        await _database.OpenConnectionAsync(cancellationToken);
}
