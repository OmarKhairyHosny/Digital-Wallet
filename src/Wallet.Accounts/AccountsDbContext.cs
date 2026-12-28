using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>
/// The EF Core side of the split in ADR 0013, connected as the restricted role. It maps
/// tables the migrations in <c>Wallet.Database</c> create; it never creates or migrates any.
/// </summary>
public sealed class AccountsDbContext(DbContextOptions<AccountsDbContext> options) : DbContext(options)
{
    /// <summary>Holders and Operators, in the one account store (ADR 0011).</summary>
    public DbSet<Account> Accounts => Set<Account>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfiguration(new AccountMapping());
}
