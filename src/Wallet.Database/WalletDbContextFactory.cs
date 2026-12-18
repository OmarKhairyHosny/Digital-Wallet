using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Wallet.Database;

/// <summary>
/// How the `dotnet ef` tooling builds the context. Adding a migration never connects,
/// so the owner connection string is needed only by commands that touch a database.
/// </summary>
public sealed class WalletDbContextFactory : IDesignTimeDbContextFactory<WalletDbContext>
{
    public const string OwnerConnectionSetting = "WALLET_DB_OWNER_CONNECTION_STRING";

    public WalletDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<WalletDbContext>();
        var ownerConnectionString = Environment.GetEnvironmentVariable(OwnerConnectionSetting);

        if (string.IsNullOrWhiteSpace(ownerConnectionString))
        {
            options.UseNpgsql();
        }
        else
        {
            options.UseNpgsql(ownerConnectionString);
        }

        return new WalletDbContext(options.Options);
    }
}
