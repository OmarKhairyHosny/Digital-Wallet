using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>
/// Gives the model in <c>Wallet.Database</c> the mappings that are not public, so its
/// migrations build the same tables <see cref="AccountsDbContext"/> reads (ADR 0013).
/// </summary>
public static class AccountsModel
{
    /// <summary>Maps the <c>session</c> table, as <see cref="AccountsDbContext"/> does.</summary>
    public static void ApplySessions(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfiguration(new SessionMapping());
    }

    /// <summary>Maps the <c>recovery_code</c> table, as <see cref="AccountsDbContext"/> does.</summary>
    public static void ApplyRecoveryCodes(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfiguration(new RecoveryCodeMapping());
    }
}
