using Npgsql;
using Wallet.Admin;

namespace Wallet.DatabaseTests.Support;

/// <summary>
/// A <see cref="FreshDatabase"/> migrated the way a developer and CI migrate one, by the
/// <c>Wallet.Admin migrate</c> command with the owner role (ADR 0013), for one test class.
/// </summary>
public sealed class AdminMigratedDatabase : IAsyncLifetime
{
    private readonly FreshDatabase _database = new();

    public async ValueTask InitializeAsync()
    {
        await _database.InitializeAsync();

        var error = new StringWriter();
        var exitCode = await AdminCommands.RunAsync(
            ["migrate"], _database.Setting, TextWriter.Null, error, CancellationToken.None);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"migrate exited with {exitCode}: {error}");
        }
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    /// <summary>An open connection as the restricted role the running app uses.</summary>
    public async Task<NpgsqlConnection> OpenAppConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_database.AppConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
