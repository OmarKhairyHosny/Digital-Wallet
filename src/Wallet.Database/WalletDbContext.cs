using Microsoft.EntityFrameworkCore;
using Wallet.Accounts;

namespace Wallet.Database;

/// <summary>
/// The model whose migrations own the whole database structure (ADR 0013).
/// </summary>
public sealed class WalletDbContext(DbContextOptions<WalletDbContext> options) : DbContext(options)
{
    public DbSet<CompatibilityProbe> CompatibilityProbes => Set<CompatibilityProbe>();

    public DbSet<Account> Accounts => Set<Account>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CompatibilityProbe>(probe =>
        {
            probe.ToTable("compatibility_probe");

            probe.HasKey(p => p.Id).HasName("pk_compatibility_probe");
            probe.Property(p => p.Id).HasColumnName("id").UseIdentityAlwaysColumn();

            probe.Property(p => p.UniqueKey).HasColumnName("unique_key");
            probe.HasIndex(p => p.UniqueKey).IsUnique().HasDatabaseName("ux_compatibility_probe_unique_key");

            probe.Property(p => p.SignedValue).HasColumnName("signed_value");

            // Its check constraint is explicit SQL in the migration (ADR 0013).
            probe.Property(p => p.NonNegativeValue).HasColumnName("non_negative_value");
        });

        // The same mapping AccountsDbContext uses, so the two agree (ADR 0013).
        modelBuilder.ApplyConfiguration(new AccountMapping());
        AccountsModel.ApplySessions(modelBuilder);
        AccountsModel.ApplyRecoveryCodes(modelBuilder);
    }
}
